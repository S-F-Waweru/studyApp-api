---
title: "The technology stack"
description: "Every technology and package StudyApp uses, what it does, and where in the code it shows up."
sidebar:
  order: 1
---

## Backend

| Technology | Version | What it does here |
|---|---|---|
| **.NET / C#** | .NET 10, C# 14 | Runtime and language for all five projects (`net10.0`, nullable reference types and implicit usings enabled) |
| **ASP.NET Core Web API** | 10 | Controllers, model binding, middleware pipeline, DI container, hosted services |
| **Entity Framework Core** | 10.0.13 | ORM: `AppDbContext`, LINQ queries, migrations, global query filters |
| **Npgsql EF Core provider** | 10.0.3 | Postgres dialect, full-text search functions (`ToTsVector`, `WebSearchToTsQuery`) |
| **PostgreSQL** | 17 | Relational store for everything, including vectors |
| **pgvector** (+ `Pgvector`, `Pgvector.EntityFrameworkCore`) | 0.3.x packages | `vector(768)` column, `CosineDistance()` → `<=>` |
| **ASP.NET Core Identity** | 10 | Users, password hashing, lockout, email confirmation and reset tokens, roles (`AppUser`, `IdentityRole<Guid>`) |
| **JWT bearer auth** (`Microsoft.AspNetCore.Authentication.JwtBearer`, `System.IdentityModel.Tokens.Jwt`) | 10 / 8.x | Signs and validates 15-minute access tokens |
| **Rate limiting** (`System.Threading.RateLimiting`) | built-in | Per-IP fixed-window limits on login and account endpoints |
| **System.Threading.Channels** | built-in | The in-memory event queue between HTTP requests and the indexing worker |
| **`BackgroundService`** | built-in | `EventProcessingWorker`, which runs for the app's lifetime |
| **`IHttpClientFactory`** | built-in | Named clients `ai-chat` and `ai-embeddings` with their own timeouts |
| **PdfPig** | 0.1.16 | PDF text, font sizes (heading detection) and embedded images |
| **DocumentFormat.OpenXml** | 3.5.1 | Word (`.docx`) and PowerPoint (`.pptx`) reading |
| **ClosedXML** | 0.105.1 | Excel (`.xlsx`) reading |
| **Markdig** | 1.4.2 | Markdown parsing into headings, paragraphs and code blocks |
| **OpenTelemetry** (+ AspNetCore, Http, EF Core, Npgsql, Runtime instrumentation, OTLP exporter) | 1.18 | Traces, metrics and logs exported to SigNoz over OTLP |
| **Scalar** (`Scalar.AspNetCore`) + `Microsoft.AspNetCore.OpenApi` | 2.x / 10 | Interactive API docs at `/scalar` in Development |
| **xUnit** + EF Core InMemory + `Xunit.SkippableFact` | 2.9 | Unit tests. Postgres-only tests are skipped unless `STUDYAPP_TEST_PG` is set |
| **Docker / Docker Compose** | — | `pgvector/pgvector:pg17` database, multi-stage API image, optional Ollama container |

:::note[Referenced but unused]
`AspNetCore.HealthChecks.NpgSql` and `AspNetCore.HealthChecks.Uris` are referenced by the
Api project, but `Program.cs` never calls `AddHealthChecks()` / `MapHealthChecks()`. There
is no health endpoint yet.
:::

## AI models (default configuration)

| Role | Default | Where configured |
|---|---|---|
| Chat | `gemma4:31b-cloud` via Ollama at `http://localhost:11434` | `appsettings.json` → `Ai` section, then the `AiSettings` DB row |
| Embeddings | `embeddinggemma:300m-qat-q4_0` (768-dim) via Ollama | Same |
| Scanned pages | Tesseract on the server, pages drawn with PDFium (`PDFtoImage`) | Same |
| Vision | Optional page reader from AI settings; otherwise an Ollama chat model | `AiSettings` row |

Any provider that speaks the **Ollama** API or the **OpenAI-compatible** API works: OpenAI,
Groq, OpenRouter, LM Studio, vLLM, llama.cpp server, and so on.

## Frontend (`ng-study-app`)

| Technology | What it does here |
|---|---|
| **Angular 21** | Standalone components, signals, new control flow (`@if`, `@for`), lazy `loadComponent` routes |
| **NgRx Signals** (`@ngrx/signals`, `@ngrx/operators`) | `signalStore` per feature, with `rxMethod` for side effects and `tapResponse` for errors |
| **RxJS 7.8** | HTTP streams, `switchMap`/`exhaustMap` concurrency, polling with `timer` |
| **Tailwind CSS 4** + **spartan-ng** (`@spartan-ng/brain`, helm components) | Styling and accessible UI primitives (dialogs, buttons, toasts) |
| **Tiptap 3** + `tiptap-markdown` | Rich-text note editor that stores Markdown |
| **Excalidraw** (web-component bundle `excalidraw-widget.js`) | Scribble canvas; its scene JSON is stored as-is |
| **markdown-it** | Renders assistant answers (HTML disabled) |
| **ngx-extended-pdf-viewer**, **mammoth**, **xlsx** | In-browser previews of PDF, Word and Excel documents |
| **lucide-angular** / **@ng-icons/lucide** | Icons |

## How the pieces talk

```mermaid
flowchart LR
    NG["Angular 21<br/>:4200"] -- "REST + JSON<br/>ApiResponse&lt;T&gt;" --> API["ASP.NET Core 10<br/>:5031"]
    API -- "EF Core / Npgsql" --> PG[("Postgres 17<br/>+ pgvector :5433")]
    API -- "HTTP JSON<br/>/api/chat, /api/embeddings" --> OL["Ollama :11434"]
    API -. "HTTP JSON<br/>/v1/chat/completions, /v1/embeddings" .-> OA["OpenAI-compatible API"]
    API -- "OTLP gRPC :4317" --> OT["SigNoz / OTel collector"]
    API -- "files/" --> FS[("Local disk")]
```
