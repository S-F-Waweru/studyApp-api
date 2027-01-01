---
title: "Clean Architecture in StudyApp"
description: "The four layers, the dependency rule, why business services live in Application, and how interfaces let the AI providers and database be swapped."
sidebar:
  order: 2
---

## The dependency rule

StudyApp is split into four production projects. **Dependencies point inward only:**

```mermaid
flowchart BT
    Domain["<b>StudyApp.Domain</b><br/>Entities, enums<br/><i>depends on: Pgvector type only</i>"]
    Application["<b>StudyApp.Application</b><br/>DTOs, services, interfaces<br/>(repositories, providers, storage, events)"]
    Infrastructure["<b>StudyApp.Infrastructure</b><br/>EF Core, repositories, AI providers,<br/>extractors, worker, Identity, email"]
    Api["<b>StudyApp.Api</b><br/>Controllers, filters, Program.cs<br/>(composition root)"]

    Application --> Domain
    Infrastructure --> Application
    Api --> Application
    Api --> Infrastructure
```

| Layer | Knows about | Must not know about |
|---|---|---|
| **Domain** | Nothing else in the solution | EF Core, HTTP, AI providers |
| **Application** | Domain | `AppDbContext`, `HttpClient`, Postgres, Ollama |
| **Infrastructure** | Application + Domain | Controllers |
| **Api** | Everything (to wire it up) | — |

## Why business logic lives in Application

The important services, `ChatService`, `RetrievalService`, `ScopeResolver`,
`SystemPromptBuilder`, `NoteService` and friends, live in **Application**, not
Infrastructure. They depend only on **interfaces** declared in Application:

```csharp
// StudyApp.Application/Chat/ChatService.cs — every dependency is an interface
public ChatService(
    IChatSessionRepository sessions,
    IChatMessageRepository messages,
    IVectorChunkRepository vectorChunks,
    IEmbeddingService embedder,
    IScopeResolver scopeResolver,
    IChatLlmService llm,
    ISystemPromptBuilder promptBuilder,
    IRetrievalService retrieval)
```

`ChatService` doesn't know whether embeddings come from Ollama or OpenAI, whether chunks
live in Postgres, or whether it runs inside a web request. That gives you:

- **Swappability.** Replacing Ollama with OpenAI is a settings change, not a code change.
  Moving files to S3 means one new `IFileStorage` implementation.
- **Testability.** Tests can pass fakes (`NullEventPublisher`, `FakeRefreshTokenRepository`,
  `CapturingEmailSender`) instead of real infrastructure.
- **Readability.** The RAG algorithm reads as business logic, without HTTP plumbing mixed in.

## The "ports" Application defines

| Interface (Application) | Implementation (Infrastructure) | Purpose |
|---|---|---|
| `IChatProvider`, `IEmbeddingProvider`, `IVisionProvider` | `Ollama*Provider`, `OpenAiCompatible*Provider` | Talk to one AI API format |
| `IChatLlmService`, `IEmbeddingService` | `ConfiguredChatLlmService`, `ConfiguredEmbeddingService` | Pick the provider from saved settings |
| `ITextExtractor` | `TextExtractor` | Source → structured blocks |
| `IEventPublisher` | `ChannelEventPublisher` (`LoggingEventPublisher` also exists) | Hand work to the background |
| `IFileStorage` | `LocalFileStorage` | Bytes on disk |
| `I*Repository` | `*Repository` (EF Core) | Persistence |
| `ICurrentUser` | `HttpContextCurrentUser` (**in Api**) | Who is calling |
| `IOwnershipFilterBypass` | `OwnershipFilterBypass` | Admin-only "see everything" |
| `IAuthService`, `ITokenService` | `AuthService`, `TokenService` | Identity flows, JWT |
| `IEmailSender` | `SmtpEmailSender`, `LoggingEmailSender` | Emails |

:::note[Why is `HttpContextCurrentUser` in Api?]
It reads `IHttpContextAccessor`, an ASP.NET Core web concept. Putting it in the Api project
keeps Infrastructure free of HTTP-request concerns, and lets the background worker run with
*no* current user, which is how the ownership filters know they're in system context.
:::

## Where the rule bends

Clean Architecture is a guideline, and StudyApp bends it in a few places:

- **`VectorChunk.Embedding` is a `Pgvector.Vector`** in the Domain project, so Domain
  references the `Pgvector` package. A purist would use `float[]` in Domain and convert in
  Infrastructure. The pragmatic choice avoids a mapping layer for a single column.
- **`IDocumentChunker` and `IImageCaptioner` are declared in Infrastructure**, not
  Application, because only the worker (also in Infrastructure) uses them.
- **`Application` references `Microsoft.Extensions.Identity.Core`** without using it.
  It's a leftover dependency.

## The composition root

All wiring happens in one place: `StudyApp.Api/Program.cs`. It's the only file that knows
every concrete type. When you add a service, register it there.
[Program.cs line by line](../program-cs/) covers every registration.
