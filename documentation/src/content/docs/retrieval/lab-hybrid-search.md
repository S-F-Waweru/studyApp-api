---
title: "Lab 4 — Hybrid search with RRF in Postgres"
description: "Standalone lab: extend the Lab 3 database with full-text search and implement vector + keyword retrieval fused by reciprocal rank fusion, with a relevance floor, diversity cap and token budget."
sidebar:
  order: 4
  label: "Lab 4 · Hybrid search"
---

**Goal:** add `GET /search?q=` to the [Lab 3](../../indexing/lab-background-indexer/) project.
It runs a vector search **and** a full-text search, fuses them with RRF, and returns the top
passages with scores. You'll *see* where each method wins.

**Time:** 45–60 minutes.

## Step 1 — Add a full-text column with a GIN index

StudyApp computes `to_tsvector` on every query. Here you'll do it properly: a generated column
and an index. In `LabDb.OnModelCreating`:

```csharp
b.Entity<Chunk>()
    .HasGeneratedTsVectorColumn(c => c.Search, "english", c => new { c.Text })
    .HasIndex(c => c.Search)
    .HasMethod("GIN");
```

And on `Chunk`:

```csharp
public NpgsqlTypes.NpgsqlTsVector Search { get; set; } = default!;
```

Because the lab uses `EnsureCreated`, drop the database (`docker rm -f lab-pg` and run it again)
and restart so the new column is created. Re-post your documents.

## Step 2 — The two retrievers

Create `Search.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Pgvector;
using Pgvector.EntityFrameworkCore;

public record Hit(Chunk Chunk, double Score);

public class HybridSearch(LabDb db, Embedder embedder)
{
    public const double MinCosine = 0.55;
    public const int RrfK = 60, FinalCount = 5, MaxPerDoc = 2, MaxTokens = 1500;

    public async Task<List<Hit>> VectorAsync(float[] q, int k, CancellationToken ct)
    {
        var v = new Vector(q);
        var rows = await db.Chunks.AsNoTracking()
            .Select(c => new { Chunk = c, Distance = c.Embedding.CosineDistance(v) })
            .OrderBy(x => x.Distance)
            .Take(k)
            .ToListAsync(ct);
        return rows.Select(r => new Hit(r.Chunk, 1 - r.Distance)).ToList();   // similarity
    }

    public async Task<List<Hit>> KeywordAsync(string query, int k, CancellationToken ct)
    {
        var rows = await db.Chunks.AsNoTracking()
            .Where(c => c.Search.Matches(EF.Functions.WebSearchToTsQuery("english", query)))
            .Select(c => new { Chunk = c, Rank = c.Search.Rank(EF.Functions.WebSearchToTsQuery("english", query)) })
            .OrderByDescending(x => x.Rank)
            .Take(k)
            .ToListAsync(ct);
        return rows.Select(r => new Hit(r.Chunk, r.Rank)).ToList();
    }
```

## Step 3 — Fuse, filter, diversify, budget

Continue the class:

```csharp
    public async Task<object> SearchAsync(string query, CancellationToken ct)
    {
        var qVec = await embedder.EmbedAsync(query, ct);

        var vector = (await VectorAsync(qVec, 20, ct)).Where(h => h.Score >= MinCosine).ToList();
        var keyword = await KeywordAsync(query, 20, ct);

        // RRF: Σ 1/(k + rank) over the lists a chunk appears in
        var fused = new[] { vector, keyword }
            .SelectMany(list => list.Select((h, i) => (h.Chunk, Rank: i + 1)))
            .GroupBy(x => x.Chunk.Id)
            .Select(g => new
            {
                g.First().Chunk,
                Rrf = g.Sum(x => 1.0 / (RrfK + x.Rank)),
                InVector = vector.Any(h => h.Chunk.Id == g.Key),
                InKeyword = keyword.Any(h => h.Chunk.Id == g.Key)
            })
            .Where(x => x.Rrf >= 1.0 / (RrfK + FinalCount))
            .OrderByDescending(x => x.Rrf)
            .ToList();

        // diversity + token budget
        var perDoc = new Dictionary<Guid, int>();
        var picked = new List<object>();
        var tokens = 0;
        foreach (var c in fused)
        {
            if (picked.Count >= FinalCount) break;
            perDoc.TryGetValue(c.Chunk.DocId, out var used);
            if (used >= MaxPerDoc) continue;
            var t = Math.Max(1, c.Chunk.Text.Length / 4);
            if (tokens + t > MaxTokens && picked.Count > 0) continue;   // try smaller ones instead of stopping
            perDoc[c.Chunk.DocId] = used + 1;
            tokens += t;
            picked.Add(new
            {
                label = $"S{picked.Count + 1}",
                rrf = Math.Round(c.Rrf, 4),
                foundBy = (c.InVector, c.InKeyword) switch { (true, true) => "both", (true, _) => "vector", _ => "keyword" },
                text = c.Chunk.Text
            });
        }

        return new { query, vectorHits = vector.Count, keywordHits = keyword.Count, tokens, results = picked };
    }
}
```

## Step 4 — Endpoint

In `Program.cs`:

```csharp
builder.Services.AddScoped<HybridSearch>();
// ...
app.MapGet("/search", (string q, HybridSearch search, CancellationToken ct) => search.SearchAsync(q, ct));
```

## Step 5 — Observe

Post a few documents with a mix of prose and identifiers (error codes, CLI flags, class
names), then compare:

```bash
curl -s "localhost:5000/search?q=how%20do%20pods%20find%20each%20other"   # mostly "vector"
curl -s "localhost:5000/search?q=kube-proxy"                              # "keyword" or "both"
curl -s "localhost:5000/search?q=what%20does%20kube-proxy%20do"           # "both" ranks first
```

Then try:

1. A **long natural question**. How many `keywordHits`? (AND semantics: often 0.)
   Build an OR query instead:
   `EF.Functions.ToTsQuery("english", string.Join(" | ", words))`, after sanitising the words.
2. Set `MinCosine = 0` and ask something unrelated. Noise gets promoted, and you'll see why the
   floor comes *before* fusion.
3. Set `RrfK = 1`. A single #1 rank now dominates the fused order.

## How StudyApp does it

| Lab | StudyApp |
|---|---|
| Generated `tsvector` column + GIN | `to_tsvector` computed per query, no index |
| `continue` on budget overflow | `break` on budget overflow |
| `foundBy` diagnostics | Not exposed; only the fused RRF score is stored |
| No scope filter | Every query is AND-ed with the `RetrievalFilter` |
