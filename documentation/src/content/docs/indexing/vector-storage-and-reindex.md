---
title: "Vector storage, status & reindexing"
description: "ReplaceForSourceAsync's transaction, SourceIndexStatusRepository, the pipeline version, and the reindex endpoints that re-queue stale or individual sources."
sidebar:
  order: 8
---

## Atomic replace: `VectorChunkRepository.ReplaceForSourceAsync`

```csharp
public async Task ReplaceForSourceAsync(Guid sourceId, IReadOnlyList<VectorChunk> chunks, CancellationToken ct = default)
{
    await using var transaction = await _context.Database.BeginTransactionAsync(ct);
    try
    {
        var existing = await _context.VectorChunks.Where(c => c.SourceId == sourceId).ToListAsync(ct);
        if (existing.Count > 0)
        {
            _context.VectorChunks.RemoveRange(existing);
            await _context.SaveChangesAsync(ct); // flush deletes before inserts
        }

        if (chunks.Count > 0)
        {
            _context.VectorChunks.AddRange(chunks);
            await _context.SaveChangesAsync(ct);
        }

        await transaction.CommitAsync(ct);
    }
    catch
    {
        await transaction.RollbackAsync(ct); // old chunks are still there
        throw;
    }
}
```

| Step | Why |
|---|---|
| `BeginTransactionAsync` | Both `SaveChangesAsync` calls join one Postgres transaction. Other connections see the old set until `COMMIT` |
| Load + `RemoveRange` + save | Deletes the old chunks first (EF needs tracked entities to delete). Loading includes the 768-float vectors, which is wasteful but correct |
| `AddRange` + save | Inserts the new chunks |
| `CommitAsync` | Readers switch atomically from old to new |
| `catch { Rollback; throw; }` | On any failure the old chunks remain, and the exception propagates to the worker's log |

:::tip[Cheaper delete]
`await _context.VectorChunks.Where(c => c.SourceId == sourceId).ExecuteDeleteAsync(ct);` runs one
`DELETE ... WHERE` without loading rows or their vectors into memory. It participates in the
same transaction. `DeleteBySourceIdAsync` would benefit too.
:::

## Status writes: `SourceIndexStatusRepository`

`StudyApp.Infrastructure/Repositories/SourceIndexStatusRepository.cs`

### `MarkAsync`

```csharp
public async Task MarkAsync(string sourceType, Guid sourceId, string status, int chunkCount = 0,
                            string? error = null, string? contentHash = null, int? pageCount = null,
                            CancellationToken ct = default)
{
    if (!Enum.TryParse<IndexStatus>(status, true, out var parsed)) parsed = IndexStatus.Failed;

    switch (sourceType.ToLowerInvariant())
    {
        case "document":
            var doc = await _context.Documents.FindAsync([sourceId], ct);
            if (doc is null) return;
            doc.IndexStatus = parsed;
            doc.ChunkCount = chunkCount;
            doc.ExtractionError = error;
            doc.IndexedAt = parsed is IndexStatus.Indexed or IndexStatus.Unchanged ? DateTime.UtcNow : doc.IndexedAt;
            if (contentHash is not null) doc.ContentHash = contentHash;
            if (pageCount is not null) doc.PageCount = pageCount;
            break;

        case "scribble": /* same, minus PageCount */ break;

        default: // notes carry no status column
            return;
    }

    await _context.SaveChangesAsync(ct);
}
```

- The status arrives as a **string** (the worker passes `IndexStatus.X.ToString()`) and is
  parsed back. Passing the enum directly would remove the round-trip, but the interface is
  string-typed.
- **`ChunkCount` and `ExtractionError` are always overwritten.** Marking `Extracting` resets
  the count to 0 and clears the old error, so the UI never shows a stale error during a retry.
- `IndexedAt` only moves forward on success.
- `contentHash` / `pageCount` are updated only when supplied.

### Reads used by the worker

```csharp
public async Task<string?> GetContentHashAsync(string sourceType, Guid sourceId, CancellationToken ct = default) =>
    sourceType.ToLowerInvariant() switch
    {
        "document" => (await _context.Documents.FindAsync([sourceId], ct))?.ContentHash,
        "scribble" => (await _context.Scribbles.FindAsync([sourceId], ct))?.ContentHash,
        _ => null                                     // notes: never "current"
    };

public async Task<int?> GetIndexedPipelineVersionAsync(Guid sourceId, CancellationToken ct = default) =>
    await _context.VectorChunks
        .Where(c => c.SourceId == sourceId)
        .MaxAsync(c => (int?)c.PipelineVersion, ct);
```

`MaxAsync(c => (int?)c.PipelineVersion)`: the cast to `int?` makes `MAX` over **zero rows**
return `null` instead of throwing "sequence contains no elements".

### Finding stale sources

```csharp
public async Task<IReadOnlyList<(string SourceType, Guid SourceId)>> GetStaleSourcesAsync(
    int pipelineVersion, int take, CancellationToken ct = default) =>
    await _context.VectorChunks
        .Where(c => c.PipelineVersion < pipelineVersion)
        .Select(c => new { c.SourceType, c.SourceId })
        .Distinct()
        .Take(take)
        .Select(x => ValueTuple.Create(x.SourceType, x.SourceId))
        .ToListAsync(ct);
```

`SELECT DISTINCT "SourceType", "SourceId" FROM "VectorChunks" WHERE "PipelineVersion" < 3 LIMIT n`.
There's an index on `PipelineVersion` for exactly this scan.

:::note[Sources with no chunks are invisible here]
Only sources that **have** chunks can be found stale. A document that failed or was never
indexed (no chunks) isn't returned. Use the per-source endpoint for those.
:::

## The pipeline version

```csharp
// StudyApp.Application/Embeddings/ExtractionPipeline.cs
// Bump whenever extraction OR chunking changes shape. Every chunk below this
// version is considered stale and will be re-embedded by the reindex job.
public static class ExtractionPipeline
{
    public const int Version = 5; // v5 = scanned PDF pages are read with OCR
}
```

This one integer is how StudyApp evolves its index safely:

1. Change a reader, the chunker, or what gets embedded.
2. Bump `Version` (3 → 4).
3. Deploy. New writes produce v4 chunks. `IsCurrentAsync` treats every v3 source as
   not-current, even with an unchanged fingerprint.
4. An admin calls `POST /api/indexing/reindex`, and all v3 sources are re-queued.

## `IndexReindexService`

`StudyApp.Infrastructure/Embeddings/IndexReindexService.cs`

```csharp
public async Task<int> ReindexSourceAsync(string sourceType, Guid sourceId, CancellationToken ct = default) =>
    await PublishAsync(sourceType, sourceId, ct) ? 1 : 0;

public async Task<int> ReindexStaleAsync(int take = 200, CancellationToken ct = default)
{
    var stale = await _status.GetStaleSourcesAsync(ExtractionPipeline.Version, take, ct);

    var queued = 0;
    foreach (var (sourceType, sourceId) in stale)
        if (await PublishAsync(sourceType, sourceId, ct)) queued++;

    return queued;
}

private async Task<bool> PublishAsync(string sourceType, Guid sourceId, CancellationToken ct)
{
    switch (sourceType.ToLowerInvariant())
    {
        case "document":
            var doc = await _documents.GetByIdAsync(sourceId);
            if (doc is null) return false;
            await _events.PublishAsync(new DomainEvent(DomainEventType.DocumentUpdated, doc.Id, SourceType.Document,
                doc.ScopeId, doc.ScopeType.ToString().ToLowerInvariant(), doc.StoragePath, DateTime.UtcNow));
            return true;
        // "scribble" → ScribbleUpdated, "note" → NoteUpdated
        default:
            return false;
    }
}
```

Re-indexing **is just publishing an `*Updated` event**. The worker does the rest, and the
fingerprint and pipeline-version check decides whether real work is needed.

Ownership: `PublishAsync` looks sources up through **repositories**, which go through the
ownership query filter:

| Endpoint | Who | Filter |
|---|---|---|
| `POST /api/indexing/reindex/{sourceType}/{sourceId}` | any authenticated user | **On**: you can only re-queue your own sources (others return `queued: 0`) |
| `POST /api/indexing/reindex` | **admin** | **Suspended** via `IOwnershipFilterBypass`, so every user's stale sources up to 500 |

:::caution[Single-source reindex of an unchanged document is a no-op]
`ReindexSourceAsync` publishes an event, but if the document's fingerprint and pipeline version
haven't changed, the worker skips it. To force re-embedding (for example after switching
the embedding **model**, which isn't part of the fingerprint), the stored `ContentHash` must be
cleared first. `DocumentService.ReplaceAsync` does that, but the reindex service doesn't. Note
also that switching embedding models makes *all* stored vectors incomparable with new query
vectors, so a model switch should clear every hash and re-index everything.
:::
