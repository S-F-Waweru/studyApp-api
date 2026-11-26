---
title: "C# & .NET patterns used throughout"
description: "The modern C# features and .NET patterns you will meet on every page — records, pattern matching, async, LINQ, DI lifetimes, options, IHttpClientFactory — each shown with a real StudyApp line."
sidebar:
  order: 4
---

This page is a reference. Skim it now, and come back when a later walkthrough uses a
feature you don't recognise.

## Records for DTOs and value types

```csharp
// StudyApp.Application/Notes/NoteDtos.cs
public record NoteDto(Guid Id, Guid ScopeId, ScopeType ScopeType, string Title, string Content,
                      DateTime CreatedAt, DateTime? UpdatedAt);
public record CreateNoteRequest(Guid ScopeId, ScopeType ScopeType, string Title, string Content);
```

A **positional record** generates a constructor, init-only properties, value equality and
`ToString()`. Records are immutable by default, which is ideal for data crossing a boundary
(HTTP in/out, service results).

**Non-destructive mutation with `with`:** copy a record and change some properties:

```csharp
// TextExtractor.cs
result = result with { SuggestedTitle = doc.Filename };
```

**Default parameter values** make optional fields:

```csharp
public record ScopeTarget(ChatScopeType TargetType, Guid TargetId,
                          bool IncludeLinked = true, bool IncludeAncestors = false);
```

**`required` + `init`** on a non-positional record forces every property to be set at
construction:

```csharp
public sealed record RetrievalFilter
{
    public required IReadOnlyList<Guid> WorkspaceIds { get; init; }
    // ...
}
```

## Nullable reference types

All projects set `<Nullable>enable</Nullable>`. `string?` may be null, while `string` is
promised non-null and the compiler warns otherwise.

- `= default!` tells the compiler "I know this looks null now; EF or the caller will fill
  it": `public string Title { get; set; } = default!;`
- `user.Email!` is the **null-forgiving** operator: "trust me, not null here".

## Pattern matching

StudyApp uses pattern matching heavily for null checks and branching.

```csharp
// "is not { } x": null check + capture into a non-nullable variable in one step
if (_currentUser.UserId is not { } userId)
    return Fail(401, "Invalid token subject.");
// userId is a Guid (not Guid?) from here on

// property pattern
if (request.EmbeddingDimensions is int dims && dims != AiSettings.EmbeddingDimension) ...

// switch expression with property patterns (AuthController.Login)
return result switch
{
    { Tokens: { } tokens } => Success(tokens),
    { Failure: LoginFailure.EmailNotConfirmed } => Fail(403, "Confirm your email address before signing in."),
    _ => Fail(401, "Invalid email or password.")
};

// "or" patterns
if (domainEvent.EventType is DomainEventType.NoteDeleted or DomainEventType.ScribbleDeleted or DomainEventType.DocumentDeleted)

// list/slice patterns on spans
if (head.Length >= 5 && head[..5].SequenceEqual("%PDF-"u8)) return DetectedFileType.Pdf;
```

`"%PDF-"u8` is a **UTF-8 string literal**: a `ReadOnlySpan<byte>` built at compile time, with
no allocation.

## Ranges and indices

```csharp
key[^4..]                 // last 4 characters (masking API keys)
spec.ContentHash[..12]    // first 12 characters (image file names)
buffer[^1]                // last element
```

## Raw string literals

Multi-line text without escaping, with indentation stripped to the closing quotes:

```csharp
public string Guardrails { get; set; } =
    """
    You are a study assistant. Answer using only the retrieved excerpts below.
    ...
    """;
```

## Collection expressions

```csharp
var knownProxies = builder.Configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? [];
var doc = await _context.Documents.FindAsync([sourceId], ct);
```

`[]` creates an empty array or list of whatever type the target needs. `[sourceId]` builds
the `object[]` that `FindAsync` expects.

## async / await

Every I/O call is asynchronous: database, HTTP, files. Rules the codebase follows:

- Methods that await end in `Async` and return `Task` / `Task<T>`.
- `CancellationToken ct = default` is threaded through the indexing and retrieval paths so a
  shutdown or aborted request stops work.
- `await using` disposes async resources (`await using var transaction = ...`).

:::caution[The one exception]
`SystemPromptBuilder.Build(...)` calls `_aiSettings.GetAsync().GetAwaiter().GetResult()`.
That's **sync-over-async**: it blocks a thread pool thread while waiting, and can deadlock
under some synchronization contexts. That overload is not called anywhere. Only
`BuildAsync` is used, so it can be deleted.
:::

## LINQ

LINQ appears in two very different forms:

1. **LINQ-to-objects** runs in memory, e.g. RRF fusion:
   `lists.SelectMany(...).GroupBy(x => x.Id).Select(...).OrderByDescending(...)`.
2. **LINQ-to-Entities** is translated to SQL by EF Core, e.g.
   `_context.VectorChunks.Where(...).OrderBy(x => x.Distance).Take(k)`.

The difference matters: in form 2, only expressions EF can translate are allowed. That's
why `VectorChunkRepository` orders over an **anonymous projection**. EF can't translate an
`ORDER BY` on a computed record property.

## Dependency injection and lifetimes

ASP.NET Core's built-in container creates objects and passes their dependencies through
constructors.

| Lifetime | One instance per… | Used in StudyApp for |
|---|---|---|
| **Singleton** | application | AI providers (stateless, use `IHttpClientFactory`), extractors, `Channel<DomainEvent>`, `IEventPublisher`, `IFileStorage`, options objects (`JwtOptions`, `AiDefaults`, `RetrievalOptions`) |
| **Scoped** | HTTP request (or manually created scope) | `AppDbContext`, every repository and service, `ICurrentUser` |
| **Transient** | resolution | (not used explicitly) |

The rule: **a singleton must never capture a scoped service**. A singleton
`EventProcessingWorker` can't inject `AppDbContext`, so it injects
`IServiceScopeFactory` and creates a scope per event:

```csharp
using var scope = _scopeFactory.CreateScope();
var vectorRepo = scope.ServiceProvider.GetRequiredService<IVectorChunkRepository>();
```

**Multiple registrations of one interface** are resolved as `IEnumerable<T>`:

```csharp
builder.Services.AddSingleton<IChatProvider, OllamaChatProvider>();
builder.Services.AddSingleton<IChatProvider, OpenAiCompatibleChatProvider>();

// ConfiguredChatLlmService
public ConfiguredChatLlmService(IAiSettingsRepository settings, IEnumerable<IChatProvider> providers)
// ... _providers.FirstOrDefault(p => p.ProviderType == config.Provider)
```

This is the **strategy pattern** through DI: all implementations are registered, and one is
chosen at runtime.

## Configuration binding

StudyApp binds config sections to plain classes and registers them as singletons:

```csharp
builder.Services.AddSingleton(builder.Configuration.GetSection("Retrieval").Get<RetrievalOptions>() ?? new RetrievalOptions());
```

Configuration layers, from lowest to highest priority: `appsettings.json` →
`appsettings.{Environment}.json` → user secrets (Development) → **environment variables**
(`Retrieval__MinScore=0.6`, where double underscore means nesting) → command line.

:::note[Options pattern]
The idiomatic alternative is `builder.Services.Configure<RetrievalOptions>(section)` plus
injecting `IOptions<RetrievalOptions>`. StudyApp registers the bound object directly, which
is simpler but reads config only once at startup.
:::

## IHttpClientFactory and named clients

```csharp
builder.Services.AddHttpClient("ai-chat", client => client.Timeout = TimeSpan.FromMinutes(5));
builder.Services.AddHttpClient("ai-embeddings", client => client.Timeout = TimeSpan.FromMinutes(2));

var client = _httpClientFactory.CreateClient("ai-chat");
```

The factory pools the underlying handlers, which avoids both socket exhaustion
(`new HttpClient()` per call) and stale DNS (one static `HttpClient` forever). The named
clients only fix **timeouts**. The base URL comes from settings **per call**, so admins can
point at a different server without a restart.

## BackgroundService

```csharp
public class EventProcessingWorker : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken) { ... }
}
builder.Services.AddHostedService<EventProcessingWorker>();
```

The host starts `ExecuteAsync` at startup and signals `stoppingToken` at shutdown. Covered
in [The worker](../../indexing/worker/).
