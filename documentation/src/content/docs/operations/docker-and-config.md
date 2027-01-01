---
title: "Docker & configuration reference"
description: "The multi-stage Dockerfile, docker-compose services, and every configuration key the API reads — with defaults and environment-variable names."
sidebar:
  order: 2
---

## Dockerfile: multi-stage build

```dockerfile
# ---------- build ----------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# restore first (separate layer) so it is cached until a csproj changes
COPY StudyApp.Domain/StudyApp.Domain.csproj StudyApp.Domain/
COPY StudyApp.Application/StudyApp.Application.csproj StudyApp.Application/
COPY StudyApp.Infrastructure/StudyApp.Infrastructure.csproj StudyApp.Infrastructure/
COPY StudyApp.Api/StudyApp.Api.csproj StudyApp.Api/
RUN dotnet restore StudyApp.Api/StudyApp.Api.csproj

COPY . .
RUN dotnet publish StudyApp.Api/StudyApp.Api.csproj -c Release -o /app/publish /p:UseAppHost=false

# ---------- runtime ----------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .
RUN mkdir -p /app/files
EXPOSE 8080
ENTRYPOINT ["dotnet", "StudyApp.Api.dll"]
```

| Technique | Benefit |
|---|---|
| Two stages (`sdk` → `aspnet`) | The final image has only the runtime (~220 MB), not the SDK (~800 MB) |
| Copy `.csproj` files, restore, *then* copy sources | Docker caches the restore layer, so code edits don't re-download NuGet packages |
| `/p:UseAppHost=false` | No native launcher: run with `dotnet StudyApp.Api.dll` |
| `/app/files` | Mount point for uploads (bind-mounted by compose) |

## docker-compose services

| Service | Image | Ports | Notes |
|---|---|---|---|
| `db` | `pgvector/pgvector:pg17` | `5433:5432` | Volume `pgdata`. Healthcheck `pg_isready` over TCP |
| `api` | built from `Dockerfile` | `5031:8080` | `depends_on: db (service_healthy)`. `ASPNETCORE_ENVIRONMENT=Development`. Migrates on boot |
| `ollama` | `ollama/ollama` | `11434` | Only with `--profile ollama`. Volume `ollama` keeps models |

The compose file is explicitly **local development only** (its header says so): Development mode
exposes Scalar, shows stack traces and auto-migrates.

## Configuration keys

Environment variable form: replace `:` with `__` (`Jwt:SigningKey` → `Jwt__SigningKey`).

| Key | Default | Purpose |
|---|---|---|
| `ConnectionStrings:Default` | `Host=localhost;Port=5433;Database=studyapp;Username=postgres;Password=postgres` | Postgres |
| `Db:MigrateOnStartup` | `false` (compose: `true`) | Run EF migrations at boot |
| `Jwt:Issuer` / `Jwt:Audience` | `studyapp-api` / `studyapp-angular` | Token validation |
| `Jwt:SigningKey` | — (random in Development) | **Required in Production**, ≥ 32 bytes |
| `Jwt:AccessTokenMinutes` | `15` | Access token lifetime |
| `Auth:AdminEmails` | `[]` | Admin role (confirmed emails only) |
| `Auth:InviteOnly` | `true` | New accounts need an invitation from an admin |
| `Auth:AllowRegistration` | `true` | `false` closes sign-up, invitations included |
| `Auth:RequireConfirmedEmail` | `false` | Block login until confirmed. Register answers 202 |
| `Auth:FrontendBaseUrl` | `http://localhost:4200` | Base of email links |
| `Email:Host` / `Port` / `UseSsl` / `Username` / `Password` / `From` | empty / 587 / true / – / – / `no-reply@studyapp.local` | SMTP. Empty host → logging sender |
| `RateLimit:LoginPerMinute` | `10` (compose 60) | Per-IP login limit |
| `RateLimit:AccountPerMinute` | `5` (compose 20) | Per-IP account-endpoint limit |
| `ForwardedHeaders:KnownProxies` / `KnownNetworks` | `[]` | Trust `X-Forwarded-For` only from these |
| `Ai:ChatBaseUrl` / `ChatModel` / `EmbeddingBaseUrl` / `EmbeddingModel` / `Guardrails` / `SystemPromptTemplate` | Ollama localhost / `gemma4:31b-cloud` / … / `embeddinggemma:300m-qat-q4_0` / built-in | **Seed only**: the `AiSettings` row wins once saved |
| `Retrieval:MinScore` … `RrfK` | see [RetrievalOptions](../../retrieval/retrieval-service/#the-knobs-retrievaloptions) | Retrieval tuning |
| `Ocr:Languages` | `eng` | Tesseract languages, e.g. `eng+fra`. Each needs its language package |
| `Ocr:TesseractPath` | found on `PATH` or in `C:\Program Files\Tesseract-OCR` | Where the program is |
| `Ocr:MinConfidence` / `Parallelism` | `70` / half the cores, at most 4 | Below this score a page counts as badly read / pages read at once |
| `Otel:Endpoint` | `http://localhost:4317` | OTLP gRPC collector |
| `ASPNETCORE_ENVIRONMENT` | `Production` | `Development` enables Scalar, the dev exception page, the ephemeral JWT key and logged email bodies |

## Secrets

| Secret | Local | Docker | Production |
|---|---|---|---|
| JWT signing key | `dotnet user-secrets` | `.env` → `JWT_SIGNING_KEY` | Secret store / orchestrator secret |
| SMTP password | user-secrets | `.env` | Secret store |
| AI API keys | via the settings API (stored in the DB) | same | same; consider encrypting at rest |
| DB password | appsettings (dev) | compose (dev) | Secret store, never the default `postgres` |

## Production checklist

- [ ] `ASPNETCORE_ENVIRONMENT=Production`, a real `Jwt__SigningKey`
- [ ] TLS at the reverse proxy and `ForwardedHeaders` configured
- [ ] CORS origin made configurable (it's hard-coded to `http://localhost:4200`)
- [ ] `Db__MigrateOnStartup` off, migrations run as a deployment step
- [ ] SMTP configured, `Auth__RequireConfirmedEmail=true`
- [ ] Persistent volume for `/app/files` and backups for Postgres and files
- [ ] Health endpoint (`AddHealthChecks().AddNpgSql(...)` + `MapHealthChecks("/health").AllowAnonymous()`). The packages are already referenced
- [ ] Upload size limits and file-name sanitisation ([File storage](../../data/file-storage/))
