---
title: "Testing"
description: "The xUnit suite — test support (multi-user InMemory database, fakes), what each test class proves, the skippable Postgres test, and which AI components most deserve tests next."
sidebar:
  order: 4
---

```bash
dotnet test                                                     # InMemory only, no database needed
dotnet test --filter "FullyQualifiedName~OwnershipFilterTests"  # one class
STUDYAPP_TEST_PG="Host=localhost;Port=5433;Username=postgres;Password=postgres" dotnet test   # + Postgres test
```

## Test support (`TestSupport.cs`)

| Helper | What it does |
|---|---|
| `TestCurrentUser.For(id)` / `.System()` / `.Anonymous()` | Fake `ICurrentUser` for each context type |
| `TestDatabase` | One **named** InMemory database; `As(userId)` creates a context acting as that user. Several users share the data, which is exactly what ownership tests need |
| `NullEventPublisher` | Records published events instead of queuing them |
| `CapturingEmailSender` + `SentEmail.Link()` | Captures emails and parses the first link's path and query, so tests can "click" confirmation/reset links |
| `FakeRefreshTokenRepository` | In-memory version of the rotation contract, with `LoseNextRotation` to simulate the race |

```csharp
// one InMemory database shared by several contexts, each acting as a different caller
public sealed class TestDatabase
{
    private readonly string _name = Guid.NewGuid().ToString();

    public AppDbContext As(ICurrentUser user) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(_name).Options, user);

    public AppDbContext As(Guid userId) => As(TestCurrentUser.For(userId));
    public AppDbContext AsSystem() => As(TestCurrentUser.System());
}
```

## What's covered

| Class | Focus | Tests |
|---|---|---|
| `OwnershipFilterTests` | Global query filters, stamping, bypass | 7 |
| `ScopeOwnershipTests` | Can't file into, parent under, or link to another user's items | 5 |
| `AuthServiceTests` | Register, login, lockout, refresh rotation and reuse, logout, admin role, reset, confirmation | 15 |
| `RefreshTokenRotationPostgresTests` | Real concurrent `RotateAsync` against Postgres (skippable) | 1 |

The suite concentrates on the **security** properties that would be catastrophic to regress:
tenant isolation and token handling.

## Why InMemory is enough here, and where it isn't

EF InMemory evaluates LINQ **in .NET**, not SQL. Query filters, stamping and Identity flows behave
the same. It **can't** run:

- `ExecuteUpdate`/`ExecuteDelete` and real transactions (→ `FakeRefreshTokenRepository` + the
  Postgres test);
- raw SQL (the folder CTEs);
- pgvector distance or full-text search (retrieval);
- row locks and concurrency.

For those, use a real Postgres. The skippable pattern (`STUDYAPP_TEST_PG` + a throwaway database
+ `MigrateAsync`) or **Testcontainers** (`Testcontainers.PostgreSql` with the
`pgvector/pgvector:pg17` image) both work.

## What to test next (AI components)

None of the AI pipeline is tested yet. In order of value per effort:

| Component | Why it's easy | Example assertions |
|---|---|---|
| `DocumentChunker` | Pure function | Tables/code atomic; heading change flushes; ~500-token packing; overlap carried |
| `MarkdownTextExtractor` | Pure | **Would catch the first-inline bug**: `"a **b** c"` → text contains `c` |
| `ScribbleCanvasExtractor` | Pure | Deleted elements skipped; frame names become heading paths; images decoded |
| `RetrievalService` | Fake `IVectorChunkRepository` | Floor applied before fusion; RRF order; `MaxPerSource`; budget always admits the first chunk |
| `SystemPromptBuilder` | Fakes | Empty sources → "no relevant context"; labels and locators formatted |
| `ScopeResolver` | InMemory + a fake folder repo | Invisible targets skipped; `IncludeLinked`; empty filter |
| `EventProcessingWorker.ProcessAsync` | Fake extractor/embedder | Fingerprint skip; atomic replace; status transitions |
| `ChatService` | Fakes | Empty filter → `ScopeUnavailableException`; LLM failure → "(Assistant unavailable…)" |

A retrieval **evaluation set** is the AI-specific next step beyond unit tests: 20–50 real questions
with the chunk(s) that should be retrieved. Measure recall@8 before and after any chunking or
threshold change.
