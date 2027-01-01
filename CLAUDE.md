# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

ASP.NET Core (.NET 10) Web API backend for StudyApp: workspaces/folders containing notes, Excalidraw "scribbles" and uploaded documents, all indexed into Postgres + pgvector and queried through a scoped RAG chat with citations. The frontend is a separate Angular repo, expected next to this one (`../ng-study-app`, dev server `http://localhost:4200`; allowed origins come from `Cors:Origins`).

Longer-form docs — read the relevant page rather than re-deriving it; where docs and code disagree, the code wins:
- `documentation/src/content/docs/` — the most current walkthrough, one page per subsystem. **Check `operations/known-gaps.md` before debugging or extending a subsystem**: it lists known bugs by file with suggested fixes.
- `PROJECT_MASTER_GUIDE.md` — older walkthrough; still useful for flows and the tools/agents design (§7–8), but partly outdated (§10 wrongly says ownership is not enforced and there are no tests).
- `PROJECT_FLOW.md` — condensed flow diagrams; `ANGULAR_API_INTEGRATION.md` — API contract as consumed by the client; `PROJECT_SPECIFICATION.md` — original spec.

## Commands

Run from the repo root (`studyApp-api/`, which holds `studyApp.slnx`):

```bash
docker compose up -d db                 # Postgres 17 + pgvector on localhost:5433 (matches appsettings)
docker compose up --build               # db + api (api on http://localhost:5031, auto-migrates)
docker compose --profile ollama up -d   # optional Ollama container (default expects Ollama on the host :11434)

dotnet build studyApp.slnx
dotnet run --project StudyApp.Api       # Development: Scalar docs at /scalar, OpenAPI at /openapi/v1.json
dotnet test                             # xUnit, EF InMemory — no database needed
dotnet test --filter "FullyQualifiedName~ClassName.MethodName"   # single test
STUDYAPP_TEST_PG="Host=localhost;Port=5433;Username=postgres;Password=postgres" dotnet test   # also runs Postgres-only tests (skipped otherwise)

# give rows created before per-user ownership to one account
docker exec -i studyapp-db psql -U postgres -d studyapp -v email=you@example.com < scripts/claim-orphaned-rows.sql

# production stack (Caddy + API + Postgres + Ollama); setup and backups in deploy/README.md
docker compose --env-file deploy/.env -f deploy/docker-compose.yml up -d --build

# EF Core migrations — DbContext lives in Infrastructure, startup project is Api
dotnet ef migrations add <Name> --project StudyApp.Infrastructure --startup-project StudyApp.Api
dotnet ef database update --project StudyApp.Infrastructure --startup-project StudyApp.Api
```

The `STUDYAPP_TEST_PG=… dotnet test` form is for Git Bash; in PowerShell set `$env:STUDYAPP_TEST_PG` first.

Documentation sites (Astro Starlight): `documentation/` (StudyApp) and `documentation-csharp/` (C# beginner course). Run inside either folder:

```bash
npm install
npm run dev                       # http://localhost:4321
npm run build && npm run check    # check verifies internal links and #anchors in dist/
npm run zip                       # studyapp-docs.zip (git-ignored) for a manual Docat upload, any name/version; documentation/ only
npm run publish                   # uploads to the public Docat site and replaces that version — only when asked
```

Pages quote code from this repo, so update the page when the quoted code changes. Links between pages must be relative (the sites are served under a `/doc/<project>/<version>/` base path).

Local `dotnet run` does **not** migrate automatically; only `Db:MigrateOnStartup=true` (set by docker-compose) does. Never edit an applied migration; add a new one (expand/contract for required columns).

Config notes: `Jwt:SigningKey` (≥ 32 bytes) is required outside Development (in Development a random key is generated per start, invalidating tokens on restart). docker-compose reads `JWT_SIGNING_KEY`, `ADMIN_EMAIL` and `SMTP_HOST` from the git-ignored `.env`. Without `Email:Host`, emails go to `LoggingEmailSender`, which logs confirmation/reset links in Development only. `Auth:RequireConfirmedEmail` (default false) blocks login until the email is confirmed. Sign-up is invite-only (`Auth:InviteOnly`, default true): admins create one-time links at `/settings/invites` (`InviteService`); addresses in `Auth:AdminEmails` may register without one until they have an account. `Auth:AllowRegistration=false` closes sign-up completely. `DataProtection:KeysPath` must be a persistent volume in containers, or pending confirmation/reset links break on redeploy. `/health` (anonymous) checks the database. `ForwardedHeaders:KnownProxies`/`KnownNetworks` must list the reverse proxy, or per-IP rate limits see only the proxy. `StudyApp.Api/files/` (uploaded bytes + extracted images) is git-ignored.

## Architecture

Clean-architecture layering: `Domain` (entities, enums) ← `Application` (DTOs, service implementations, repository *interfaces*, provider interfaces) ← `Infrastructure` (EF Core `AppDbContext`, repository implementations, AI providers, extractors, background worker, Identity) ← `Api` (controllers, `Program.cs` composition root). Note that business services (`NoteService`, `ChatService`, `RetrievalService`, `ScopeResolver`, …) live in **Application**, not Infrastructure. All DI wiring is in `Program.cs`; register new services there.

**Response envelope.** Responses — including model-validation 400s and rate-limit 429s — are `ApiResponse<T>` (`Application/Common`). The one exception is 204, which has no body; bodiless framework errors (401/403/404) get the envelope from `UseStatusCodePages` in `Program.cs`. Controllers inherit `ApiControllerBase` and return `Success(...)` / `Fail(...)`. The Angular interceptor only understands this shape, so keep it for new endpoints and error paths. Enums serialize as strings.

**Auth.** JWT bearer + ASP.NET Identity (`AppUser` in Infrastructure). A fallback authorization policy makes **every endpoint authenticated by default**; opt out with `[AllowAnonymous]`. `MapInboundClaims = false`, so the user id is the literal `sub` claim, exposed via `ICurrentUser` (impl in `Api/Identity/HttpContextCurrentUser.cs`). Refresh tokens are stored only as SHA-256 hashes, rotate within a `FamilyId`, and reuse of a revoked token revokes the whole family. Login has both a per-IP rate limiter (`RateLimitPolicies.Login`) and Identity per-account lockout; register, password-reset and confirmation endpoints use the tighter `RateLimitPolicies.Account`. Password/lockout policy lives in `IdentitySetup.ConfigureOptions` (shared with tests). Middleware order `UseForwardedHeaders → UseCors → UseAuthentication → UseAuthorization → UseRateLimiter` matters.

**Roles.** `Roles.Admin` is granted and revoked on login from `Auth:AdminEmails`, and only for a confirmed email. Roles travel as the `role` claim (`RoleClaimType` is set because inbound claim mapping is off). `/api/ai/*`, `/api/invites` and `POST /api/indexing/reindex` are admin-only.

**Ownership is enforced in `AppDbContext`, not in repositories.** Entities implementing `IOwnedEntity` (Workspace, Note, Scribble, Document, ChatSession) get `OwnerUserId` stamped on insert and a global query filter; Folder, ChatMessage, ChatSessionScope and NoteScribbleLink inherit it through their parent. Filters are off only when there is no HTTP request (`ICurrentUser.IsSystemContext`, e.g. the indexing worker) or inside `IOwnershipFilterBypass.Suspend()`, which is for admin-only endpoints that must see every user's rows. Raw SQL (the recursive folder CTEs in `FolderRepository`) bypasses filters, so it must only be called with an id that already passed a filtered lookup. When filing into a caller-supplied scope, call `IScopeResolver.EnsureScopeAccessibleAsync`; throwing `ResourceNotFoundException` is turned into a 404 envelope by `Api/Filters/ResourceNotFoundExceptionFilter`.

**Indexing is asynchronous (event-driven).** Note/Scribble/Document services write the row (status `Pending`) and publish a `DomainEvent` via `IEventPublisher` into a bounded `Channel<DomainEvent>`; the HTTP request returns immediately. `Infrastructure/Events/EventProcessingWorker` (single-reader `BackgroundService`, creates its own DI scope per event) then: fingerprints extracted content and skips if unchanged *and* `ExtractionPipeline.Version` matches → extracts (format readers in `Infrastructure/Embeddings/Readers`, magic-byte detection) → reads scanned PDF pages with Tesseract (`Embeddings/Ocr`; only badly read pages go to the online page reader, if an admin set one) → captions large images with the vision model → structure-aware chunking (`DocumentChunker`) → embeds (768-dim) → atomically replaces the source's `VectorChunk`s → marks status. **Bump `ExtractionPipeline.Version` when you change extraction/chunking**; that marks existing chunks stale, and `POST /api/indexing/reindex` then re-queues them (up to 500 sources per call). The queue is in-memory and `DropOldest`: events are lost on overflow (on start the worker re-queues stale sources and documents/scribbles left `Pending` or `Extracting`). Changing the embedding dimension means changing `AiSettings.EmbeddingDimension`, the `vector(768)` column mapping and adding a migration. Deletes must remove bytes, row, *and* publish a `*Deleted` event, or stale vectors keep being cited.

**Chat / RAG.** `ChatService.SendMessageAsync`: session targets (`ChatSessionScope`) → `ScopeResolver` produces a `RetrievalFilter` (explicit id lists — the security boundary for what retrieval may see; empty filter → `ScopeUnavailableException` → 409, never silently widen) → embed query → `RetrievalService` (hybrid vector + keyword, fused, budgeted; tunables in `RetrievalOptions` / `Retrieval` config) → last 12 messages → `SystemPromptBuilder` (guardrails + workspace context + `[S1]…` sources) → `IChatLlmService`. Provider failures are stored as an "(Assistant unavailable: …)" message rather than thrown. Sources are persisted per message as `SourcesJson`.

**AI providers.** Three separate roles — chat (`IChatProvider`), embedding (`IEmbeddingProvider`), vision (`IVisionProvider`, the optional page reader in AI settings; falls back to the chat model only when that is Ollama) — each with Ollama and OpenAI-compatible implementations registered as multiple singletons; `Configured*Service` picks one by the settings' provider type. Base URLs come from settings per call (named `HttpClient`s `ai-chat` / `ai-embeddings` only fix timeouts). Settings precedence: the `AiSettings` DB row (written via `PUT /api/ai/settings`) wins once it exists; `appsettings` `Ai` section / `Ai__*` env vars only seed the first read. In the settings API, an API key of `null` means keep, `""` means clear.

All provider calls go through `AiHttp`, which turns failures into user-readable `InvalidOperationException`s. A stored key is dropped when the base URL moves to another host (`AiKeys.ForHost`). Embeddings use `embeddinggemma:300m-qat-q4_0` with query/document prefixes (`EmbeddingPrompts`); `RetrievalOptions.MinScore` is tuned for that model. Saving a different embedding model marks every chunk stale and re-indexes; the worker also re-queues stale sources on start.

**OCR.** `TesseractOcr` runs the `tesseract` program (in the Docker image; on Windows `winget install UB-Mannheim.TesseractOCR`), configured by the `Ocr` section. Scanned pages and pictures must never reach an online service unless the page reader is switched on; `OcrTests` covers this.

**Storage & telemetry.** `IFileStorage` → `LocalFileStorage` at `<ContentRoot>/files`. Uploaded files are stored as `<id><ext>`; the client's file name is display text only. The 50 MB upload limit is set in both `DocumentsController` and `deploy/Caddyfile`. OpenTelemetry traces/metrics/logs export via OTLP to `Otel:Endpoint` (SigNoz); export fails softly if no collector is running.
