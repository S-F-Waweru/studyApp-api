---
title: "Vector search & pgvector"
description: "Cosine similarity from first principles, exact vs approximate nearest-neighbour search, and how pgvector puts vectors inside Postgres."
sidebar:
  order: 3
---

## Measuring "closeness": cosine similarity

Given two vectors **a** and **b**, cosine similarity is the cosine of the angle between them:

```text
                 a · b            Σ aᵢ·bᵢ
cos(a, b) = ───────────── = ─────────────────────
             ‖a‖ · ‖b‖      √(Σ aᵢ²) · √(Σ bᵢ²)
```

- **1.0**: same direction (same meaning)
- **0**: unrelated (perpendicular)
- **−1**: opposite (rare in practice for text embeddings, which mostly fall between 0.2 and 0.9)

It ignores vector *length* and only compares *direction*, which is what you want: a long
paragraph and a short sentence about the same topic should still match.

**Cosine distance** is `1 − similarity`, so 0 means identical. Databases sort by distance
(ascending). StudyApp converts back to a similarity score
(`StudyApp.Application/Repositories/IVectorChunkRepository.cs`):

```csharp
public record ScoredChunk(VectorChunk Chunk, double Distance)
{
    public double Score => 1.0 - Distance; // cosine distance -> similarity
}
```

:::note[C# note: positional records]
`record ScoredChunk(VectorChunk Chunk, double Distance)` declares an immutable type with two
init-only properties, a constructor, value equality and a readable `ToString()` in one line.
The body adds a *computed* property, `Score`. Records are StudyApp's default for DTOs and
small value types.
:::

### A worked example in C#

```csharp
static double Cosine(float[] a, float[] b)
{
    double dot = 0, na = 0, nb = 0;
    for (var i = 0; i < a.Length; i++)
    {
        dot += a[i] * b[i];
        na  += a[i] * a[i];
        nb  += b[i] * b[i];
    }
    return dot / (Math.Sqrt(na) * Math.Sqrt(nb));
}
```

You'll write and run exactly this in [Lab 1](../lab-first-ai-calls/).

## Nearest-neighbour search

"Find the passages most similar to the question" means: find the *k* stored vectors with
the smallest distance to the query vector. This is **k-nearest-neighbour (kNN)** search.

| Approach | How | Accuracy | Speed |
|---|---|---|---|
| **Exact (sequential scan)** | Compute the distance to every row, sort | Perfect | O(n). Fine up to ~100k rows |
| **Approximate (ANN) index**: HNSW, IVFFlat | Navigate a pre-built graph or cluster structure | ~95–99% recall | Milliseconds at millions of rows |

**HNSW** (Hierarchical Navigable Small World) builds a layered graph in which each vector
links to its near neighbours, and a search walks the graph greedily toward the query.

:::caution[Current state in StudyApp]
StudyApp's migrations create **no HNSW or IVFFlat index** on `VectorChunks.Embedding`, so
every vector query is an **exact sequential scan**. That's correct and fast enough for a
personal study app (thousands to tens of thousands of chunks). When you need an index:

```sql
CREATE INDEX ix_vectorchunks_embedding_hnsw
ON "VectorChunks" USING hnsw ("Embedding" vector_cosine_ops);
```

Add it as a new EF migration with `migrationBuilder.Sql(...)`. HNSW has a catch for
*filtered* search, which StudyApp relies on: the index returns the top candidates *before*
the `WHERE` filter is applied, so a narrow filter (one note) can return fewer than *k*
rows. The comment on `SearchVectorAsync` already anticipates this ("over-fetch
deliberately"). With an index you would also raise `hnsw.ef_search` or use pgvector's
iterative scans (`SET hnsw.iterative_scan = relaxed_order`, pgvector ≥ 0.8).
:::

## pgvector: vectors inside Postgres

[pgvector](https://github.com/pgvector/pgvector) is a Postgres extension that adds:

- a column type `vector(n)`;
- distance operators: `<=>` cosine distance, `<->` Euclidean (L2), `<#>` negative inner product;
- index types `hnsw` and `ivfflat`.

StudyApp enables it in its first vector migration
(`Migrations/20260817135433_AddDocumentAndVectorChunk.cs`):

```csharp
migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS vector;");
// ...
Embedding = table.Column<Vector>(type: "vector(768)", nullable: false),
```

and runs the `pgvector/pgvector:pg17` Docker image, which ships with the extension.

### From C# to SQL

Three NuGet packages connect EF Core to pgvector:

| Package | Role |
|---|---|
| `Pgvector` | The `Pgvector.Vector` CLR type (wraps a `float[]`) |
| `Pgvector.EntityFrameworkCore` | Maps `Vector` to the `vector` column and translates `.CosineDistance()` into `<=>` |
| `Npgsql.EntityFrameworkCore.PostgreSQL` | The Postgres provider itself |

Registration in `Program.cs`, where `UseVector()` is the important part:

```csharp
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Default"), o => o.UseVector()));
```

The LINQ query in `VectorChunkRepository.SearchVectorAsync`:

```csharp
.Select(c => new { Chunk = c, Distance = c.Embedding.CosineDistance(vector) })
.OrderBy(x => x.Distance)
.Take(k)
```

is translated into SQL similar to:

```sql
SELECT v.*, v."Embedding" <=> @query AS "Distance"
FROM "VectorChunks" AS v
WHERE (v."ScopeType" = 'workspace' AND v."ScopeId" = ANY(@workspaceIds)) OR ...
ORDER BY "Distance"
LIMIT @k;
```

[Search queries](../../retrieval/search-queries/) walks through this method line by line.

## Why Postgres and not a dedicated vector database?

| | Postgres + pgvector | Dedicated vector DB (Qdrant, Pinecone, Weaviate…) |
|---|---|---|
| Ops | One database for everything | A second system to run, back up, secure |
| Consistency | Chunks and rows in one transaction (`ReplaceForSourceAsync`) | Two writes that can disagree |
| Filtering | Full SQL `WHERE`, joins | Metadata filters, varying power |
| Keyword search | Built-in full-text search (used for hybrid) | Varies |
| Scale | Comfortable to millions of vectors | Built for billions |

For an app like StudyApp, one database is the right trade-off.

## Key takeaways

- Cosine similarity compares direction. Distance = 1 − similarity.
- Exact search is O(n) and perfectly accurate. ANN indexes (HNSW) trade a little recall
  for speed, and they interact badly with very selective filters.
- pgvector makes vectors an ordinary column, so retrieval is SQL with a `WHERE` and
  `ORDER BY embedding <=> query`.
