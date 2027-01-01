---
title: "Vector & keyword search queries"
description: "VectorChunkRepository.SearchVectorAsync and SearchKeywordAsync line by line — the scope predicate, pgvector cosine distance, Postgres full-text search, and the EF Core translation gotchas the comments warn about."
sidebar:
  order: 2
---

`StudyApp.Infrastructure/Repositories/VectorChunkRepository.cs`

## The scope predicate (shared by every query)

```csharp
.Where(c =>
    (c.ScopeType == "workspace" && filter.WorkspaceIds.Contains(c.ScopeId)) ||
    (c.ScopeType == "folder"    && filter.FolderIds.Contains(c.ScopeId))    ||
    (c.SourceType == "document" && filter.DocumentIds.Contains(c.SourceId)) ||
    (c.SourceType == "note"     && filter.NoteIds.Contains(c.SourceId))     ||
    (c.SourceType == "scribble" && filter.ScribbleIds.Contains(c.SourceId)))
```

`list.Contains(column)` in LINQ-to-Entities becomes `column = ANY(@list)` in Postgres, with the
list sent as **one array parameter**, not inlined values. The query plan is reused and nothing
can be injected through the ids.

The same predicate is repeated in `SearchVectorAsync`, `SearchKeywordAsync` and `CountAsync`.
Extracting it into an `Expression<Func<VectorChunk, bool>>` helper would remove the triplication
(a change to the security boundary should happen in **one** place).

## `SearchVectorAsync`

```csharp
public async Task<IReadOnlyList<ScoredChunk>> SearchVectorAsync(float[] queryEmbedding, RetrievalFilter filter, int k, CancellationToken ct = default)
{
    var vector = new Vector(queryEmbedding);

    // order over an anonymous projection: EF cannot translate an ORDER BY on a
    // constructor-bound record property (it inlines new ScoredChunk(...).Distance)
    var rows = await _context.VectorChunks
        .AsNoTracking()
        .Where(/* scope predicate */)
        .Select(c => new { Chunk = c, Distance = c.Embedding.CosineDistance(vector) })
        .OrderBy(x => x.Distance)
        .Take(k)
        .ToListAsync(ct);

    return rows.Select(r => new ScoredChunk(r.Chunk, r.Distance)).ToList();
}
```

| Line | Explanation |
|---|---|
| `new Vector(queryEmbedding)` | Wraps the `float[]` in pgvector's CLR type so it can be a SQL parameter |
| `AsNoTracking()` | Read-only results: EF doesn't snapshot them for change tracking, which is faster and uses less memory |
| `.Select(c => new { Chunk = c, Distance = c.Embedding.CosineDistance(vector) })` | `CosineDistance` is translated by `Pgvector.EntityFrameworkCore` to `"Embedding" <=> @vector` |
| `.OrderBy(x => x.Distance).Take(k)` | `ORDER BY ... LIMIT k`: the k nearest neighbours |
| projection into `ScoredChunk` **after** `ToListAsync` | The comment explains it: if you `Select` into the record *before* ordering, EF can't translate `ORDER BY new ScoredChunk(...).Distance`. Ordering over an anonymous type, then mapping in memory, avoids it |

Generated SQL, approximately:

```sql
SELECT v.*, v."Embedding" <=> @vector AS "Distance"
FROM "VectorChunks" AS v
WHERE (v."ScopeType" = 'workspace' AND v."ScopeId" = ANY (@workspaceIds))
   OR (v."ScopeType" = 'folder'    AND v."ScopeId" = ANY (@folderIds))
   OR (v."SourceType" = 'document' AND v."SourceId" = ANY (@documentIds))
   OR (v."SourceType" = 'note'     AND v."SourceId" = ANY (@noteIds))
   OR (v."SourceType" = 'scribble' AND v."SourceId" = ANY (@scribbleIds))
ORDER BY "Distance"
LIMIT @k;
```

`k` is `RetrievalOptions.VectorCandidateCount` = **24**: an over-fetch, because the retrieval
service then filters by score, fuses and applies diversity caps down to **8**.

## `SearchKeywordAsync`

```csharp
public async Task<IReadOnlyList<ScoredChunk>> SearchKeywordAsync(string query, RetrievalFilter filter, int k, CancellationToken ct = default)
{
    // the tsquery stays inline: hoisting it into a local makes EF treat it as a
    // parameter it evaluates client-side, where the DbFunction call cannot run
    var rows = await _context.VectorChunks
        .AsNoTracking()
        .Where(c =>
            (/* scope predicate */)
            && EF.Functions.ToTsVector("english", c.ChunkText)
                .Matches(EF.Functions.WebSearchToTsQuery("english", query)))
        .Select(c => new
        {
            Chunk = c,
            Distance = EF.Functions.ToTsVector("english", c.ChunkText)
                .Rank(EF.Functions.WebSearchToTsQuery("english", query)) * -1 // rank descending -> fake distance
        })
        .OrderBy(x => x.Distance)
        .Take(k)
        .ToListAsync(ct);

    return rows.Select(r => new ScoredChunk(r.Chunk, r.Distance)).ToList();
}
```

| Piece | SQL | Meaning |
|---|---|---|
| `ToTsVector("english", c.ChunkText)` | `to_tsvector('english', "ChunkText")` | Stemmed lexemes of the chunk |
| `WebSearchToTsQuery("english", query)` | `websearch_to_tsquery('english', @query)` | Parses the question like a search box: words become AND, `"quoted phrase"`, `-exclude`, `or` |
| `.Matches(...)` | `@@` | Keep only matching chunks |
| `.Rank(...)` | `ts_rank(...)` | Relevance, higher is better |
| `* -1` | | Turns "higher is better" into a pseudo-distance, so the same `OrderBy` and `ScoredChunk` shape can be reused. `Score` (= 1 − distance) becomes `1 + rank`, but RRF ignores scores, so it doesn't matter |

Why the comment about "inline"? If you write `var tsQuery = EF.Functions.WebSearchToTsQuery(...)`
as a local variable, EF sees a **value** to send as a parameter and tries to *execute*
`WebSearchToTsQuery` in .NET, where it only throws ("this method is for use with EF queries").
Keeping the call inside the expression tree lets EF translate it to SQL.

:::caution[AND semantics hurt natural questions]
`websearch_to_tsquery('english', 'how do services route traffic to pods')` produces
`'servic' & 'rout' & 'traffic' & 'pod'` (stop-words like *how*, *do*, *to* are dropped).
**All** remaining terms must appear in the chunk. Long natural-language questions often match
nothing, so the keyword list is empty and hybrid search silently degrades to vector-only. Many
systems build an **OR** query for the keyword leg (`plainto_tsquery` terms joined with `|`)
and let ranking sort it out.
:::

:::note[No full-text index]
`to_tsvector(...)` is computed for every candidate row at query time. Fine at small scale. For
growth, add a stored generated column and a GIN index in a migration:

```sql
ALTER TABLE "VectorChunks"
  ADD COLUMN "SearchVector" tsvector GENERATED ALWAYS AS (to_tsvector('english', "ChunkText")) STORED;
CREATE INDEX ix_vectorchunks_search ON "VectorChunks" USING gin ("SearchVector");
```
:::

## `CountAsync`, `GetByIdsAsync`

```csharp
public async Task<int> CountAsync(RetrievalFilter filter, CancellationToken ct = default) =>
    await _context.VectorChunks.Where(/* scope predicate */).CountAsync(ct);
```

`CountAsync` powers `GET /api/chat/sessions/{id}/scope` ("this chat can see 342 chunks").
`GetByIdsAsync` fetches chunks by id and has no scope predicate. It isn't called anywhere today;
if it ever serves user requests, it must be scoped.
