---
title: "Hybrid search & reciprocal rank fusion"
description: "Why vector search alone misses exact terms, how Postgres full-text search fills the gap, and how reciprocal rank fusion combines two incomparable score scales."
sidebar:
  order: 6
---

## Where vector search fails

Embeddings are excellent at *meaning* and weak at *exact tokens*:

| Question | Vector search | Keyword search |
|---|---|---|
| "how do pods find each other" | ✅ finds "Service discovery via DNS" | ❌ no shared words |
| "error CS8618" | ❌ the code is noise to the embedding | ✅ exact match |
| "what does `kube-proxy` do" | ⚠️ maybe | ✅ exact match |
| "ResourceNotFoundException" | ⚠️ maybe | ✅ exact match |

Identifiers, error codes, product names and acronyms are where keyword search wins.
**Hybrid search** runs both and merges the results.

## Keyword search in Postgres: full-text search

Postgres has built-in full-text search (FTS):

- `to_tsvector('english', text)` turns text into normalised **lexemes**: lower-cased,
  stemmed, stop-words removed (`"Services are routing"` → `'rout':3 'servic':1`).
- `websearch_to_tsquery('english', 'pods "load balancer" -ingress')` parses a
  search-engine-style query (quotes, `-`, `or`) into a `tsquery`.
- `@@` tests whether a document matches a query. `ts_rank` scores how well.

StudyApp uses exactly these through EF Core's Npgsql functions
(`VectorChunkRepository.SearchKeywordAsync`):

```csharp
EF.Functions.ToTsVector("english", c.ChunkText)
    .Matches(EF.Functions.WebSearchToTsQuery("english", query))
// ...
EF.Functions.ToTsVector("english", c.ChunkText)
    .Rank(EF.Functions.WebSearchToTsQuery("english", query))
```

:::note[Performance note]
Computing `to_tsvector` on every row at query time is a sequential scan. At larger scale,
add a stored generated `tsvector` column with a GIN index. StudyApp doesn't have one yet
(see [Known gaps](../../operations/known-gaps/)).
:::

## The fusion problem

You now have two ranked lists with **incomparable scores**:

- vector: cosine similarity, ~0.4–0.9;
- keyword: `ts_rank`, ~0.0–0.1 and unbounded in principle.

You can't add them, and normalising them is fragile. **Reciprocal rank fusion (RRF)**
ignores the scores and uses only the **ranks**:

```text
RRF(chunk) = Σ over each list L that contains the chunk of   1 / (k + rank_L(chunk))
```

with `k = 60` (the constant from the original paper, and StudyApp's `RrfK`).

### Worked example

| Chunk | Vector rank | Keyword rank | RRF score |
|---|---|---|---|
| A | 1 | 3 | 1/61 + 1/63 = **0.0323** |
| B | 2 | — | 1/62 = 0.0161 |
| C | — | 1 | 1/61 = 0.0164 |
| D | 5 | 2 | 1/65 + 1/62 = **0.0315** |

A and D, which **both** lists like, rise to the top. B and C, found by only one list, follow.
That's the behaviour you want: agreement between two very different retrieval methods is
strong evidence of relevance.

Why `k = 60`? It flattens the curve so that rank 1 versus rank 2 matters little
(1/61 vs 1/62), while appearing in a list at all matters a lot. A small `k` (e.g. 1) would
let a single #1 rank dominate.

## StudyApp's RRF in C#

From `StudyApp.Application/Retrieval/RetrievalService.cs`:

```csharp
var fused = lists
    .SelectMany(list => list.Select((hit, rank) => new { hit.Chunk.Id, hit.Chunk, Rank = rank + 1 }))
    .GroupBy(x => x.Id)
    .Select(g => new
    {
        Chunk = g.First().Chunk,
        Score = g.Sum(x => 1.0 / (_options.RrfK + x.Rank))
    })
    .OrderByDescending(x => x.Score)
    .ToList();
```

Read it as:

1. For each list, number its hits 1, 2, 3, … (`Select((hit, rank) => …)` gives a 0-based
   index, so `+ 1`).
2. Flatten both lists into one sequence (`SelectMany`).
3. Group the entries for the same chunk (`GroupBy(x => x.Id)`).
4. Sum `1 / (k + rank)` per chunk.
5. Sort by the fused score.

:::tip[Design decision: relevance floor before fusion]
RRF gives **every** candidate a score, including the 24th-nearest vector that is barely
related. StudyApp filters vector hits by `MinScore = 0.55` **before** fusion, then drops
fused scores below `1 / (k + FinalCount)`. In effect, a chunk must rank inside the top
`FinalCount` (8) of at least one list. Full walkthrough in
[Retrieval service](../../retrieval/retrieval-service/).
:::

## Key takeaways

- Vector search finds meaning. Keyword search finds exact terms. You want both.
- RRF merges ranked lists without comparing their scores: `Σ 1/(k + rank)`, `k = 60`.
- Filter weak candidates *before* fusing, or RRF promotes noise.
