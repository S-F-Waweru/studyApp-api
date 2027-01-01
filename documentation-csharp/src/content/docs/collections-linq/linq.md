---
title: "LINQ"
description: "Querying collections with Where, Select, OrderBy, GroupBy, Sum, Any, First, Take, SelectMany and Distinct — deferred execution, method chains, and a full StudyApp-style ranking example."
sidebar:
  order: 3
---

**LINQ** (Language-Integrated Query) is a set of extension methods on `IEnumerable<T>` for
filtering, transforming and aggregating data. You'll read it on nearly every page of StudyApp.

```csharp
record Chunk(string Source, string Text, double Score, int Tokens);

var chunks = new List<Chunk>
{
    new("k8s.pdf",  "Services select pods…", 0.81, 520),
    new("k8s.pdf",  "kube-proxy programs…",  0.74, 480),
    new("notes",    "Pods get an IP…",        0.62, 300),
    new("k8s.pdf",  "Ingress routes…",        0.58, 610),
    new("recipes",  "Banana bread…",          0.31, 200),
};
```

(As before, put the `record` declaration *after* your top-level code when running this.)

## The core operators

```csharp
chunks.Where(c => c.Score >= 0.55)            // filter
      .OrderByDescending(c => c.Score)        // sort
      .Select(c => c.Text)                    // transform each item
      .Take(3)                                // first 3
      .ToList();                              // materialise into a List<string>
```

| Operator | Does | Example |
|---|---|---|
| `Where` | keep items matching a condition | `.Where(c => c.Score >= 0.55)` |
| `Select` | transform each item | `.Select(c => c.Text)` |
| `Select((item, i) => …)` | …with its index | `.Select((c, i) => $"[S{i + 1}] {c.Text}")` |
| `OrderBy` / `OrderByDescending` / `ThenBy` | sort | `.OrderByDescending(c => c.Score)` |
| `Take(n)` / `Skip(n)` / `TakeLast(n)` | slicing | `.TakeLast(3)` |
| `First` / `FirstOrDefault` | first item (or default/null) | `.FirstOrDefault(p => p.Type == wanted)` |
| `Any` / `All` | does any / every item match? | `.Any(c => c.Tokens > 1000)` |
| `Count` / `Sum` / `Max` / `Min` / `Average` | aggregate | `.Sum(c => c.Tokens)` |
| `GroupBy` | group by a key | `.GroupBy(c => c.Source)` |
| `SelectMany` | flatten nested lists | `lists.SelectMany(l => l)` |
| `Distinct` | remove duplicates | `.Select(c => c.Source).Distinct()` |
| `ToList` / `ToArray` / `ToDictionary` / `ToHashSet` | materialise | `.ToDictionary(t => t.Name)` |

## Deferred execution

```csharp
var query = chunks.Where(c => c.Score > 0.5);   // nothing has run yet
chunks.Add(new("x", "late", 0.9, 10));
Console.WriteLine(query.Count());               // 5 — the query runs NOW and sees the new item
```

A LINQ query is a **recipe**. It runs when you enumerate it (`foreach`, `ToList`, `Count`,
`First`…). Call `.ToList()` when you want a snapshot, or when you'll enumerate more than once.

## GroupBy and aggregation

```csharp
foreach (var group in chunks.GroupBy(c => c.Source))
    Console.WriteLine($"{group.Key}: {group.Count()} chunks, {group.Sum(c => c.Tokens)} tokens");
// k8s.pdf: 3 chunks, 1610 tokens …
```

## A StudyApp-style example: fusing two ranked lists

StudyApp combines vector-search and keyword-search results with **reciprocal rank fusion**. Here
is the same LINQ shape, simplified:

```csharp
var vectorList  = new[] { "A", "B", "C" };   // chunk ids, best first
var keywordList = new[] { "C", "A", "D" };

var fused = new[] { vectorList, keywordList }
    .SelectMany(list => list.Select((id, index) => (Id: id, Rank: index + 1)))   // flatten with ranks
    .GroupBy(x => x.Id)                                                          // same chunk together
    .Select(g => (Id: g.Key, Score: g.Sum(x => 1.0 / (60 + x.Rank))))            // RRF score
    .OrderByDescending(x => x.Score)
    .ToList();

foreach (var (id, score) in fused) Console.WriteLine($"{id}: {score:F4}");
// A: 0.0325   C: 0.0323   B: 0.0161   D: 0.0159
```

If you can read this, you can read the [real one](/doc/studyapp/latest/retrieval/retrieval-service/#step-1-reciprocal-rank-fusion).

:::caution[Common mistakes]
- `First()` throws on an empty sequence. Use `FirstOrDefault()` and check for null.
- Enumerating a query twice runs it twice (expensive if it's a database query).
- `Select` returns a **new** sequence. It never modifies the original.
:::

:::tip[Where StudyApp uses this]
LINQ is everywhere: [retrieval](/doc/studyapp/latest/retrieval/retrieval-service/),
[chunk dedupe in the worker](/doc/studyapp/latest/indexing/worker/), and the
[EF Core queries](/doc/studyapp/latest/retrieval/search-queries/), where LINQ is translated to SQL.
:::

## Exercises

Using the `chunks` list above:

1. List the texts of relevant chunks (score ≥ 0.55), best first.
2. Print the total tokens of relevant chunks and whether any single chunk exceeds 600 tokens.
3. Take relevant chunks best-first, but **at most 2 per source**. (Hint: a `Dictionary` + loop,
   or `GroupBy` + `Take(2)` + `SelectMany`.)
4. Label the top 3 as `[S1] …`, `[S2] …`, `[S3] …`.

<details>
<summary>Solutions</summary>

```csharp
var relevant = chunks.Where(c => c.Score >= 0.55).OrderByDescending(c => c.Score).ToList();

// 1
foreach (var t in relevant.Select(c => c.Text)) Console.WriteLine(t);

// 2
Console.WriteLine(relevant.Sum(c => c.Tokens));          // 1910
Console.WriteLine(relevant.Any(c => c.Tokens > 600));    // True

// 3
var capped = relevant
    .GroupBy(c => c.Source)
    .SelectMany(g => g.Take(2))
    .OrderByDescending(c => c.Score)
    .ToList();   // k8s.pdf 0.81, k8s.pdf 0.74, notes 0.62 — Ingress (3rd from k8s.pdf) dropped

// 4
foreach (var line in relevant.Take(3).Select((c, i) => $"[S{i + 1}] {c.Text}"))
    Console.WriteLine(line);
```

</details>
