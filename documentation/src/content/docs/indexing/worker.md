---
title: "The worker, line by line"
description: "EventProcessingWorker walked through completely — the BackgroundService loop, per-event DI scopes, deletes, fingerprint skipping, extraction, chunk dedupe, embedding, image persistence and the atomic swap."
sidebar:
  order: 3
---

`StudyApp.Infrastructure/Events/EventProcessingWorker.cs` is the heart of indexing: about 160
lines that turn events into vectors.

## The class and its dependencies

```csharp
// Runs in the background for the app's lifetime, one event at a time.
public class EventProcessingWorker : BackgroundService
{
    private readonly Channel<DomainEvent> _channel;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<EventProcessingWorker> _logger;

    public EventProcessingWorker(Channel<DomainEvent> channel, IServiceScopeFactory scopeFactory, ILogger<EventProcessingWorker> logger)
    { _channel = channel; _scopeFactory = scopeFactory; _logger = logger; }
```

- `BackgroundService` is the base class for long-running hosted services. You override
  `ExecuteAsync`, and the host calls it once at startup.
- Hosted services are **singletons**, so the worker can only inject singletons: the channel,
  the scope factory and a logger. Everything database-related is resolved **per event**
  from a fresh scope.

## The loop

```csharp
protected override async Task ExecuteAsync(CancellationToken stoppingToken)
{
    await foreach (var domainEvent in _channel.Reader.ReadAllAsync(stoppingToken))
    {
        try
        {
            await ProcessAsync(domainEvent, stoppingToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed processing event {EventType} for {SourceId}", domainEvent.EventType, domainEvent.SourceId);
        }
    }
}
```

| Line | Explanation |
|---|---|
| `await foreach (... ReadAllAsync(stoppingToken))` | An async stream: waits (without a thread) for the next event, ends when the app shuts down (`stoppingToken` cancelled) |
| `try { await ProcessAsync(...) }` | **One event at a time**, sequentially. No two events are processed concurrently, so there are no races on the same source |
| `catch (Exception ex)` | **A failing event must never kill the worker.** If the exception escaped, `ExecuteAsync` would end and indexing would stop until restart (and since .NET 8 the host may stop the whole app on an unhandled `BackgroundService` exception) |
| Structured logging `{EventType}`, `{SourceId}` | Named placeholders become searchable fields in SigNoz, not just text |

:::tip[Design decision: sequential processing]
One-at-a-time is slow for big backlogs but **safe**: two `ScribbleUpdated` events for the same
canvas can never interleave their delete/insert. To add parallelism later, partition by
`SourceId` (e.g. N channels, `hash(SourceId) % N`) so one source always lands on the same
consumer.
:::

## `ProcessAsync`, part 1: a scope per event

```csharp
private async Task ProcessAsync(DomainEvent domainEvent, CancellationToken ct)
{
    using var scope = _scopeFactory.CreateScope();
    var vectorRepo = scope.ServiceProvider.GetRequiredService<IVectorChunkRepository>();
    var statusRepo = scope.ServiceProvider.GetRequiredService<ISourceIndexStatusRepository>();
    var extractor  = scope.ServiceProvider.GetRequiredService<ITextExtractor>();
    var chunker    = scope.ServiceProvider.GetRequiredService<IDocumentChunker>();
    var embedder   = scope.ServiceProvider.GetRequiredService<IEmbeddingService>();
    var storage    = scope.ServiceProvider.GetRequiredService<IFileStorage>();

    var sourceTypeStr = domainEvent.SourceType.ToString().ToLowerInvariant();
```

- `CreateScope()` gives this event its **own** `AppDbContext`, with a clean change tracker and
  a fresh connection from the pool. It's disposed (`using var`) when the event finishes. A
  long-lived shared `DbContext` would grow its change tracker forever and break after the
  first error.
- **Ownership filters are off** inside this scope: there's no `HttpContext`, so
  `HttpContextCurrentUser.IsSystemContext` is `true`. The worker sees every user's rows, which
  is correct, since it's processing a specific id it was told about.
- `"note" | "scribble" | "document"` is the lower-case string form used in `VectorChunk.SourceType`.

## Part 2: deletes

```csharp
    if (domainEvent.EventType is DomainEventType.NoteDeleted or DomainEventType.ScribbleDeleted or DomainEventType.DocumentDeleted)
    {
        await vectorRepo.DeleteBySourceIdAsync(domainEvent.SourceId, ct);
        await statusRepo.MarkAsync(sourceTypeStr, domainEvent.SourceId, IndexStatus.Pending.ToString(), ct: ct);
        return;
    }
```

Remove every chunk of the source. The `MarkAsync` call is effectively a no-op: the row was
already deleted, and `MarkAsync` returns early when it can't find it.

## Part 3: the fingerprint short-circuit

```csharp
    // 1. fingerprint BEFORE any expensive work — this is what makes scribble autosave cheap
    var fingerprint = await extractor.FingerprintAsync(sourceTypeStr, domainEvent.SourceId, ct);
    var alreadyIndexed = await IsCurrentAsync(vectorRepo, statusRepo, sourceTypeStr, domainEvent.SourceId, fingerprint, ct);
    if (alreadyIndexed)
    {
        _logger.LogInformation("Unchanged {SourceType} {SourceId} — skipping re-embed", sourceTypeStr, domainEvent.SourceId);
        return;
    }
```

```csharp
private static async Task<bool> IsCurrentAsync(IVectorChunkRepository vectorRepo, ISourceIndexStatusRepository statusRepo,
    string sourceType, Guid sourceId, string fingerprint, CancellationToken ct)
{
    if (string.IsNullOrEmpty(fingerprint)) return false;

    var stored = await statusRepo.GetContentHashAsync(sourceType, sourceId, ct);
    if (stored != fingerprint) return false;

    var version = await statusRepo.GetIndexedPipelineVersionAsync(sourceId, ct);
    return version == ExtractionPipeline.Version;
}
```

A source is "current" only if **both**:

1. its stored content hash equals the new fingerprint, **and**
2. its existing chunks were produced by the **current** pipeline version (`MAX(PipelineVersion)`
   of its chunks).

Condition 2 is what makes "bump `ExtractionPipeline.Version` and re-index" work even when the
content didn't change.

The fingerprint itself is computed per source type in `TextExtractor.FingerprintAsync`
([Extraction](../extraction/)):

| Source | Fingerprint of |
|---|---|
| Document | SHA-256 of the **raw file bytes** |
| Scribble | SHA-256 of the **extracted** text blocks + image sizes (so moving a shape doesn't count as a change) |
| Note | SHA-256 of title + content. But notes have no `ContentHash` column, so `GetContentHashAsync` returns `null` and notes are **always** re-indexed |

:::caution[Edge case: hash written before success]
The hash is stored when the status becomes `Extracting` (next step), **before** extraction
succeeds. If extraction or embedding then fails, a later event with the same content finds a
matching hash. If old chunks at the current pipeline version still exist, it skips, leaving
**stale chunks from the previous content** in place. Storing the hash only together with the
final `Indexed` mark would close this gap.
:::

## Part 4: mark extracting, extract, handle failure and empty

```csharp
    await statusRepo.MarkAsync(sourceTypeStr, domainEvent.SourceId, IndexStatus.Extracting.ToString(), contentHash: fingerprint, ct: ct);

    // 2. extract (may call a vision model — hence the fingerprint check above)
    var extraction = await extractor.ExtractAsync(sourceTypeStr, domainEvent.SourceId, ct);
    if (extraction.FailureReason is not null)
    {
        await statusRepo.MarkAsync(sourceTypeStr, domainEvent.SourceId, IndexStatus.Failed.ToString(), error: extraction.FailureReason, ct: ct);
        _logger.LogWarning("Extraction failed for {SourceType} {SourceId}: {Reason}", sourceTypeStr, domainEvent.SourceId, extraction.FailureReason);
        return;
    }

    if (extraction.IsEmpty)
    {
        await statusRepo.MarkAsync(sourceTypeStr, domainEvent.SourceId, IndexStatus.Skipped.ToString(), ct: ct);
        _logger.LogInformation("No extractable content for {SourceType} {SourceId}", sourceTypeStr, domainEvent.SourceId);
        return;
    }
```

- `Extracting` is visible to the polling client immediately, so the spinner reads "Extracting…".
- **Expected failures are values, not exceptions**: `ExtractionResult.Failed("Unsupported file
  type…")` sets `FailureReason`. The worker stores it in `ExtractionError`, where the UI shows it.
- `IsEmpty` means no block has text or image bytes (an empty canvas, a scanned PDF with no
  usable images). It's marked `Skipped`, not `Failed`.

:::caution[Old chunks survive Failed/Skipped]
Both early returns leave the source's **previous** chunks in the index. If a document is
replaced by an unreadable file, or a scribble is cleared, chat can still cite the old content.
Calling `vectorRepo.DeleteBySourceIdAsync` before returning `Skipped` (and arguably `Failed`)
would keep the index truthful.
:::

## Part 5: chunk, dedupe, embed, persist images

```csharp
    // 3. chunk + dedupe, then embed everything BEFORE touching the existing index
    var specs = chunker.Chunk(extraction.Blocks);
    var seen = new HashSet<string>();
    var fresh = new List<VectorChunk>(specs.Count);

    foreach (var (spec, index) in specs.Select((s, i) => (s, i)))
    {
        if (!seen.Add(spec.ContentHash)) continue; // repeated headers/footers in PDFs

        var embedding = await embedder.EmbedAsync(spec.Text, ct);
```

| Line | Explanation |
|---|---|
| `chunker.Chunk(blocks)` | Pure function: blocks → `ChunkSpec`s ([The chunker](../chunker/)) |
| `new List<VectorChunk>(specs.Count)` | Pre-sized list, a small allocation optimisation |
| `specs.Select((s, i) => (s, i))` | Pairs each spec with its index. Deconstructed in the `foreach` as `(spec, index)` |
| `seen.Add(hash)` | `HashSet.Add` returns `false` if already present. Identical chunks (a PDF footer on every page) are embedded once |
| `embedder.EmbedAsync(spec.Text, ct)` | One embedding call per chunk |

:::caution[Embedded text ≠ stored text]
The worker embeds **`spec.Text`** (the chunk body *without* the heading breadcrumb) but stores
**`spec.EmbedText`** (heading + body) in `ChunkText`. The chunker's design (and its comment)
intends the heading to be part of the vector, so passing `spec.EmbedText` to `EmbedAsync`
looks like the intended behaviour. Changing it is an extraction change: bump
`ExtractionPipeline.Version`.
:::

```csharp
        // Image bytes are persisted here, not in the chunker, so extraction/chunking stay IO-free.
        var imagePath = spec.ImageBytes is { Length: > 0 }
            ? (await storage.SaveAsync(
                    $"images/{sourceTypeStr}",
                    $"{domainEvent.SourceId:N}_{spec.ContentHash[..12]}{ImageExtension(spec.ImageContentType)}",
                    new MemoryStream(spec.ImageBytes)))
                .Replace('\\', '/')   // storage-relative in DB, not OS-specific
            : null;
```

- `spec.ImageBytes is { Length: > 0 }` is a property pattern meaning "not null and non-empty".
- Caption chunks keep the figure's bytes, which are saved as
  `files/images/document/<sourceId>_<hash12>.png`. The **content hash in the name** makes the
  file name stable across re-indexes (the same image overwrites itself).
- `{domainEvent.SourceId:N}` formats the GUID without dashes.
- `.Replace('\\', '/')` stores a forward-slash path regardless of OS, so a DB written on Windows
  works in a Linux container.

:::caution[Image files are never cleaned up]
Deleting a document deletes its upload and chunks, but files under `files/images/...` stay on
disk. Nothing in the API serves them yet (`ImagePath` is stored for a future "show the
figure" feature).
:::

```csharp
        fresh.Add(new VectorChunk
        {
            SourceId = domainEvent.SourceId,
            SourceType = sourceTypeStr,
            SourceTitle = spec.SourceTitle ?? extraction.SuggestedTitle,
            ScopeId = domainEvent.ScopeId,          // denormalised from the event
            ScopeType = domainEvent.ScopeType,
            ChunkText = spec.EmbedText,
            HeadingPath = spec.HeadingPath,
            Locator = spec.Locator,
            Kind = spec.Kind,
            ChunkIndex = index,
            TokenCount = ExtractionPipeline.EstimateTokens(spec.EmbedText),
            ImagePath = imagePath,
            ContentHash = spec.ContentHash,
            PipelineVersion = ExtractionPipeline.Version,
            Embedding = new Pgvector.Vector(embedding)
        });
    }
```

Each chunk is a self-contained retrieval record: text, provenance, scope, version and vector.
`SourceTitle` falls back to the extraction's suggested title (file name, note title, scribble
title), because the chunker never sets one itself.

:::note[Scope comes from the event]
`ScopeId`/`ScopeType` are taken from the **event**, which was built when the event was
published. Notes and documents can't be moved between folders today, so this is always
current. If "move" is ever added, it must publish an event (or update chunk scopes), or
folder-scoped chats would search the old location.
:::

## Part 6: the atomic swap

```csharp
    // 4. atomic swap
    await vectorRepo.ReplaceForSourceAsync(domainEvent.SourceId, fresh, ct);
    await statusRepo.MarkAsync(sourceTypeStr, domainEvent.SourceId, IndexStatus.Indexed.ToString(),
                               chunkCount: fresh.Count, pageCount: extraction.PageCount, ct: ct);

    _logger.LogInformation("Indexed {Count} chunks for {SourceType} {SourceId}", fresh.Count, sourceTypeStr, domainEvent.SourceId);
}
```

`ReplaceForSourceAsync` deletes the old chunks and inserts the new ones **in one database
transaction** ([Vector storage](../vector-storage-and-reindex/)). Because embedding finished
*before* this call, a chat running during re-indexing sees either the complete old set or the
complete new set, never a half-indexed source.

## The helper

```csharp
private static string ImageExtension(string? contentType) => contentType switch
{
    "image/png" => ".png",
    "image/jpeg" or "image/jpg" => ".jpg",
    "image/webp" => ".webp",
    _ => ".bin"
};
```

A switch expression mapping MIME types to file extensions.

## Sequence of one document upload

```mermaid
sequenceDiagram
    participant API as DocumentService
    participant CH as Channel
    participant W as Worker
    participant X as TextExtractor
    participant V as Vision model
    participant E as Embedding model
    participant DB as Postgres

    API->>DB: INSERT Document (Pending)
    API->>CH: DocumentCreated
    CH-->>W: event
    W->>X: FingerprintAsync → SHA-256(bytes)
    W->>DB: compare ContentHash + MAX(PipelineVersion)
    W->>DB: UPDATE Document SET Extracting, ContentHash
    W->>X: ExtractAsync
    X->>X: detect type, read PDF → blocks
    X->>V: caption each large image
    V-->>X: dense description
    X-->>W: ExtractionResult
    W->>W: Chunk → ChunkSpec[] → dedupe
    loop each chunk
        W->>E: embed(text)
        E-->>W: float[768]
    end
    W->>DB: BEGIN · DELETE old chunks · INSERT new · COMMIT
    W->>DB: UPDATE Document SET Indexed, ChunkCount, PageCount
```
