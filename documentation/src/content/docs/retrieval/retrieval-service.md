---
title: "The retrieval service, line by line"
description: "RetrievalService in full — relevance floor, hybrid candidate lists, reciprocal rank fusion, the RRF threshold, per-source diversity caps, the token budget, and how [S1] labels are assigned."
sidebar:
  order: 3
---

`StudyApp.Application/Retrieval/RetrievalService.cs` turns a question into the **ordered,
budgeted list of passages** that goes into the prompt. Theory:
[Hybrid search & RRF](../../ai-fundamentals/hybrid-search-and-rrf/).

## The knobs: `RetrievalOptions`

```csharp
public class RetrievalOptions
{
    public double MinScore { get; set; } = 0.30;       // for embeddinggemma: matches score 0.4+, unrelated text under 0.2
    public int VectorCandidateCount { get; set; } = 24; // over-fetch, then filter
    public int KeywordCandidateCount { get; set; } = 16;
    public int FinalCount { get; set; } = 8;
    public int MaxPerSource { get; set; } = 3;          // diversity: one PDF must not dominate
    public int MaxSources { get; set; } = 6;
    public int MaxContextTokens { get; set; } = 6_000;  // total prompt budget for retrieved context
    public bool HybridEnabled { get; set; } = true;
    public int RrfK { get; set; } = 60;                 // reciprocal rank fusion constant
}
```

Bound from the optional `Retrieval` config section, so `Retrieval__MinScore=0.6` overrides it
without code changes.

## The pipeline

```mermaid
flowchart LR
    Q["query + embedding<br/>+ RetrievalFilter"] --> V["vector top-24"]
    V --> F1["drop cosine &lt; 0.30"]
    Q --> K["keyword top-16<br/>(if hybrid)"]
    F1 --> R["RRF fuse<br/>Σ 1/(60+rank)"]
    K --> R
    R --> T["drop RRF &lt; 1/(60+8)"]
    T --> D["diversity:<br/>≤3 per source, ≤6 sources, ≤8 total"]
    D --> B["token budget ≤ 6,000"]
    B --> S["label S1…Sn<br/>RetrievalResult"]
```

## Step 0: candidate lists with a relevance floor

```csharp
public async Task<RetrievalResult> RetrieveAsync(string query, float[] queryEmbedding,
    RetrievalFilter filter, CancellationToken ct = default)
{
    // relevance floor first: RRF gives every candidate a rank, so a bad nearest
    // neighbour would otherwise be promoted just for showing up in the list
    var candidates = await _chunks.SearchVectorAsync(queryEmbedding, filter, _options.VectorCandidateCount, ct);
    var vectorHits = candidates.Where(hit => hit.Score >= _options.MinScore).ToList();

    var lists = new List<IReadOnlyList<ScoredChunk>> { vectorHits };

    if (_options.HybridEnabled && !string.IsNullOrWhiteSpace(query))
    {
        var keywordHits = await _chunks.SearchKeywordAsync(query, filter, _options.KeywordCandidateCount, ct);
        if (keywordHits.Count > 0) lists.Add(keywordHits);
    }

    if (vectorHits.Count == 0 && lists.Count == 1)
        lists[0] = candidates.Where(hit => hit.Score >= _options.MinScore * 2 / 3).ToList();
```

- **Nearest isn't the same as relevant.** In a workspace about Kubernetes, the nearest chunk to
  "banana bread recipe" is still *some* Kubernetes chunk, at cosine ~0.1. The floor (0.30 for
  `embeddinggemma`) removes it. This value is **model-specific**: other embedding models have
  different score ranges. Tune it by logging scores for good and bad matches
  ([Lab 1, step 4](../../ai-fundamentals/lab-first-ai-calls/#step-4--experiment)).
- **Broad requests get a second chance.** "Summarize my notes" resembles no passage in particular. When
  neither search finds anything, the closest chunks above two thirds of the floor are used instead.
- The keyword list has **no** floor of its own. A full-text match is already evidence.
- `lists` is a list of ranked lists, ready for fusion.

## Step 1: reciprocal rank fusion

```csharp
    // 1. fuse by Reciprocal Rank Fusion — cancels out incomparable score scales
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

| Operator | Effect |
|---|---|
| `list.Select((hit, rank) => ...)` | The indexed overload of `Select`: `rank` is the 0-based position. `+ 1` makes it 1-based |
| `new { hit.Chunk.Id, hit.Chunk, Rank }` | Anonymous type. `hit.Chunk.Id` becomes a property named `Id` (name inference) |
| `SelectMany` | Flattens both lists into one sequence of (chunk, rank) entries |
| `GroupBy(x => x.Id)` | Entries for the same chunk from different lists end up together |
| `g.Sum(x => 1.0 / (k + x.Rank))` | The RRF formula |
| `OrderByDescending(x => x.Score)` | Best fused score first |

Note that the **original similarity is discarded** here. From this point, `Score` is the RRF
score (~0.016–0.033), which is also what's stored in `RetrievedSource.Score`.

## Step 2: the RRF threshold

```csharp
    // 2. drop weak matches (RRF scores are small; require at least one list to rank it well)
    var threshold = 1.0 / (_options.RrfK + _options.FinalCount);
    var relevant = fused.Where(x => x.Score >= threshold).ToList();
```

`1 / (60 + 8) ≈ 0.0147`. A chunk passes if its fused score is at least what **rank 8 in a single
list** would give. So:

- in vector-only mode (no keyword hits), only the top 8 vector hits survive;
- a chunk ranked 20th by vectors (`1/80 = 0.0125`) fails alone, but passes if it is also found
  by keyword search (`1/80 + 1/(60+r)` ≥ 0.0147 for any keyword rank r ≤ 16).

That's the "agreement boosts" effect of hybrid search, expressed as a threshold.

## Step 3: diversity caps

```csharp
    // 3. diversity caps
    var perSource = new Dictionary<Guid, int>();
    var selected = new List<(Domain.Entities.VectorChunk Chunk, double Score)>();

    foreach (var candidate in relevant)
    {
        if (selected.Count >= _options.FinalCount) break;

        var sourceId = candidate.Chunk.SourceId;
        perSource.TryGetValue(sourceId, out var used);
        if (used >= _options.MaxPerSource) continue;
        if (perSource.Count >= _options.MaxSources && !perSource.ContainsKey(sourceId)) continue;

        perSource[sourceId] = used + 1;
        selected.Add((candidate.Chunk, candidate.Score));
    }
```

Walk the candidates best-first and accept a chunk unless:

| Rule | Why |
|---|---|
| already 8 selected → stop | `FinalCount` |
| this source already has 3 → skip | `MaxPerSource`: one 300-page PDF must not fill every slot, or questions spanning notes and docs only see the PDF |
| already 6 distinct sources and this is a 7th → skip | `MaxSources`: bounds how many different things the model must reconcile |

`perSource.TryGetValue(sourceId, out var used)` sets `used = 0` when the key is missing, which
makes a concise counter.

## Step 4: the token budget

```csharp
    // 4. token budget
    var budgeted = new List<(Domain.Entities.VectorChunk Chunk, double Score)>();
    var tokens = 0;
    foreach (var item in selected)
    {
        if (tokens + item.Chunk.TokenCount > _options.MaxContextTokens && budgeted.Count > 0) break;
        tokens += item.Chunk.TokenCount;
        budgeted.Add(item);
    }
```

Add chunks in order until the next one would exceed 6,000 estimated tokens. The
`&& budgeted.Count > 0` guard means **the best chunk is always included**, even if it alone is
over budget (an oversized spreadsheet table, for example). Otherwise an oversized top result
would leave the prompt with nothing.

`break` (not `continue`) means a too-large chunk at position 3 also excludes the smaller chunks
after it. A `continue` would fill the budget more completely, at the cost of skipping rank order.

## Step 5: labels

```csharp
    var sources = budgeted.Select((item, i) => new RetrievedSource(
        Label: $"S{i + 1}",
        ChunkId: item.Chunk.Id,
        SourceId: item.Chunk.SourceId,
        SourceType: item.Chunk.SourceType,
        Title: item.Chunk.SourceTitle,
        Locator: item.Chunk.Locator,
        HeadingPath: item.Chunk.HeadingPath,
        Score: item.Score)).ToList();

    return new RetrievalResult(budgeted.Select(b => b.Chunk).ToList(), sources);
}
```

```csharp
public record RetrievedSource(string Label, Guid ChunkId, Guid SourceId, string SourceType,
    string? Title, string? Locator, string? HeadingPath, double Score);

public record RetrievalResult(IReadOnlyList<VectorChunk> Chunks, IReadOnlyList<RetrievedSource> Sources);
```

`Chunks[i]` and `Sources[i]` are **parallel lists**: index `i` is the chunk labelled
`S{i+1}`. `SystemPromptBuilder` relies on that pairing to print `[S1] … chunk text`.

## A worked run

Question: "What does kube-proxy do?" (scope: one workspace; illustrative numbers)

| Stage | Result |
|---|---|
| Vector top-24 | 24 chunks, cosine 0.81 → 0.42 |
| Floor ≥ 0.30 | 11 chunks remain |
| Keyword top-16 | 3 chunks contain `kube-proxy` (one is the vector #1, one is vector #9, one wasn't in the vector list) |
| RRF | vector #1 + keyword #1 = 0.0328 (top), vector #9 + keyword #2 = 0.0306, … |
| Threshold ≥ 0.0147 | 9 chunks |
| Diversity | handbook PDF capped at 3 → 8 chunks from 4 sources |
| Budget | 8 × ~520 tokens = 4,160 ≤ 6,000 → all 8 |
| Labels | S1 … S8 |

:::tip[Debugging retrieval]
When an answer is wrong, check retrieval before blaming the model: look at the stored
`SourcesJson` of the assistant message. If the right passage isn't among the sources, the
problem is chunking, embedding or the thresholds, not the LLM.
:::
