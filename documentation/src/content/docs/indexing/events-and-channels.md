---
title: "Domain events & the channel"
description: "DomainEvent, the publishers, and System.Threading.Channels as an in-process queue — bounded capacity, DropOldest, single reader — with the trade-offs versus a real message broker."
sidebar:
  order: 2
---

## The event contract

`StudyApp.Application/Events/DomainEvent.cs`

```csharp
public record DomainEvent(
    DomainEventType EventType,
    Guid SourceId,
    SourceType SourceType,
    Guid ScopeId,
    string ScopeType,       // "workspace" | "folder"
    string? ContentRef,     // pointer to content — for Note, just the source_id is enough
    DateTime Timestamp
);

public enum DomainEventType
{
    NoteCreated, NoteUpdated, NoteDeleted,
    ScribbleCreated, ScribbleUpdated, ScribbleDeleted,
    DocumentCreated, DocumentUpdated, DocumentDeleted
}

public enum SourceType { Note, Scribble, Document }
```

- The event carries **identifiers, not content**. The worker re-reads the row, so it always
  indexes the *latest* version even if three updates were queued.
- `ScopeId` / `ScopeType` travel with the event because the worker copies them onto every
  `VectorChunk` (denormalised for filter speed).
- `ContentRef` is informational (`StoragePath` for documents, the id for notes/scribbles).
  The worker doesn't use it.
- A typed `DomainEventType` enum instead of strings makes typos a compile error.

## Publishing from the services

Every write path ends with a publish. From `NoteService`:

```csharp
public async Task<NoteDto> CreateAsync(CreateNoteRequest request)
{
    await _scopes.EnsureScopeAccessibleAsync(request.ScopeId, request.ScopeType); // security first

    var note = new Note { ScopeId = request.ScopeId, ScopeType = request.ScopeType,
                          Title = request.Title, Content = request.Content };
    await _repository.AddAsync(note);                    // 1. row committed
    await PublishAsync(note, DomainEventType.NoteCreated); // 2. then announce it
    return ToDto(note);
}

private Task PublishAsync(Note note, DomainEventType eventType) =>
    _events.PublishAsync(new DomainEvent(
        EventType: eventType,
        SourceId: note.Id,
        SourceType: SourceType.Note,
        ScopeId: note.ScopeId,
        ScopeType: note.ScopeType.ToString().ToLowerInvariant(),
        ContentRef: note.Id.ToString(),
        Timestamp: DateTime.UtcNow));
```

**Order matters:** the row is saved *before* the event is published. If it were the other way
round, the worker could pick up the event, find no row, and fail.

| Service | Events published |
|---|---|
| `NoteService` | `NoteCreated`, `NoteUpdated`, `NoteDeleted` |
| `ScribbleService` | `ScribbleCreated`, `ScribbleUpdated` (every autosave!), `ScribbleDeleted` |
| `DocumentService` | `DocumentCreated` (upload), `DocumentUpdated` (`ReplaceAsync`, currently not exposed by any endpoint), `DocumentDeleted` |
| `IndexReindexService` | `*Updated` for each source it re-queues |

## `ChannelEventPublisher`

`StudyApp.Infrastructure/Events/ChannelEventPublisher.cs`

```csharp
public class ChannelEventPublisher : IEventPublisher
{
    private readonly Channel<DomainEvent> _channel;

    public ChannelEventPublisher(Channel<DomainEvent> channel) => _channel = channel;

    public async Task PublishAsync(DomainEvent domainEvent) =>
        await _channel.Writer.WriteAsync(domainEvent);
}
```

The whole publisher is one line: write to the channel. The `Channel<DomainEvent>` singleton
is injected, and the same instance is injected into the worker, which is what connects the
two.

`LoggingEventPublisher` (logs the event and does nothing else) is a leftover from before the
worker existed. It isn't registered.

## What a `Channel<T>` is

`System.Threading.Channels` provides an **in-memory, thread-safe, async producer/consumer
queue**:

```mermaid
flowchart LR
    P1["Request 1<br/>Writer.WriteAsync"] --> CH[["Channel&lt;DomainEvent&gt;"]]
    P2["Request 2<br/>Writer.WriteAsync"] --> CH
    P3["Request N"] --> CH
    CH --> R["Worker<br/>Reader.ReadAllAsync"]
```

- **Writers** never block on the consumer. They enqueue and return.
- The **reader** `await`s items: `await foreach (var e in channel.Reader.ReadAllAsync(ct))`
  uses no thread while the queue is empty.

The registration in `Program.cs`:

```csharp
builder.Services.AddSingleton(Channel.CreateBounded<DomainEvent>(new BoundedChannelOptions(10_000)
{
    FullMode = BoundedChannelFullMode.DropOldest,
    SingleReader = true
}));
```

| Option | Effect | Why |
|---|---|---|
| `CreateBounded(10_000)` | At most 10,000 queued events | An unbounded queue under an autosave storm is a memory leak |
| `FullMode = DropOldest` | When full, discard the **oldest** queued event and accept the new one | Writers never wait, and recent changes win |
| `SingleReader = true` | Optimised for one consumer | There's exactly one worker |

:::caution[DropOldest and deletes]
Dropping an old `NoteUpdated` is harmless: a newer event for the same note re-reads the
latest row. Dropping a **`*Deleted`** event is not, because its chunks would stay in the index
forever. At 10,000 events this is unlikely in a personal app, but for robustness, deletes
could remove chunks **synchronously** in the service, or the worker could periodically purge
chunks whose source row no longer exists.
:::

## In-process channel vs. a message broker

| | `Channel<T>` (StudyApp) | RabbitMQ / Azure Service Bus / Kafka |
|---|---|---|
| Setup | Zero | Extra infrastructure |
| Survives a restart? | **No.** Queued events are lost | Yes (durable queues) |
| Multiple API instances | Each has its own queue and worker | One shared queue, competing consumers |
| Retries / dead-letter | Hand-written (none today) | Built in |

What happens on a restart? Sources whose event was queued but not processed stay `Pending`.
The fix is cheap: `POST /api/indexing/reindex/{type}/{id}` per source, or a startup job that
re-publishes everything still `Pending`/`Extracting`. For a durable design without a broker,
look at the **transactional outbox** pattern: write the event to a table in the same
transaction as the row, and let the worker poll that table.
