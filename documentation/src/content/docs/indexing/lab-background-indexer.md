---
title: "Lab 3 — A background indexer with pgvector"
description: "Standalone lab: build an API that accepts text, returns immediately, and indexes it in the background — Channel<T>, BackgroundService with per-item DI scopes, a paragraph chunker, embeddings, and an atomic replace into Postgres + pgvector."
sidebar:
  order: 9
  label: "Lab 3 · Background indexer"
---

**Goal:** `POST /docs` stores a document and returns `202 Accepted` at once. A background
worker chunks it, embeds each chunk, and swaps the chunks into a pgvector table. `GET /docs/{id}`
shows the indexing status.

**You'll practise:** `Channel<T>`, `BackgroundService`, `IServiceScopeFactory`, EF Core + pgvector,
transactions, status tracking.

**Time:** 60–90 minutes. **Needs:** Docker, Ollama with `nomic-embed-text`.

## Step 1 — Database

```bash
docker run -d --name lab-pg -e POSTGRES_PASSWORD=postgres -p 5434:5432 pgvector/pgvector:pg17
```

## Step 2 — Project and packages

```bash
mkdir ai-lab3 && cd ai-lab3
dotnet new web
dotnet add package Npgsql.EntityFrameworkCore.PostgreSQL
dotnet add package Pgvector.EntityFrameworkCore
```

## Step 3 — Model and context

`Data.cs`:

```csharp
using Microsoft.EntityFrameworkCore;
using Pgvector;

public enum Status { Pending, Indexing, Indexed, Failed }

public class Doc
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public Status Status { get; set; } = Status.Pending;
    public int ChunkCount { get; set; }
    public string? Error { get; set; }
}

public class Chunk
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DocId { get; set; }
    public int Index { get; set; }
    public string Text { get; set; } = "";
    public Vector Embedding { get; set; } = default!;
}

public class LabDb(DbContextOptions<LabDb> options) : DbContext(options)
{
    public DbSet<Doc> Docs => Set<Doc>();
    public DbSet<Chunk> Chunks => Set<Chunk>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.HasPostgresExtension("vector");
        b.Entity<Doc>().Property(d => d.Status).HasConversion<string>();
        b.Entity<Chunk>().Property(c => c.Embedding).HasColumnType("vector(768)");
        b.Entity<Chunk>().HasIndex(c => c.DocId);
    }
}
```

## Step 4 — Chunker (paragraph packing)

`Chunker.cs`:

```csharp
public static class Chunker
{
    // pack paragraphs up to ~targetTokens (4 chars ≈ 1 token), like StudyApp's DocumentChunker rule 4
    public static List<string> Chunk(string text, int targetTokens = 300)
    {
        var chunks = new List<string>();
        var current = new System.Text.StringBuilder();

        foreach (var paragraph in text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (current.Length > 0 && (current.Length + paragraph.Length) / 4 > targetTokens)
            {
                chunks.Add(current.ToString());
                current.Clear();
            }
            if (current.Length > 0) current.Append("\n\n");
            current.Append(paragraph);
        }
        if (current.Length > 0) chunks.Add(current.ToString());
        return chunks;
    }
}
```

## Step 5 — Embedding client

`Embedder.cs`:

```csharp
using System.Net.Http.Json;
using System.Text.Json.Serialization;

public class Embedder(HttpClient http)
{
    public async Task<float[]> EmbedAsync(string text, CancellationToken ct)
    {
        using var response = await http.PostAsJsonAsync("/api/embeddings", new { model = "nomic-embed-text", prompt = text }, ct);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<EmbeddingResponse>(ct);
        return body!.Embedding.Length == 768 ? body.Embedding
            : throw new InvalidOperationException($"Expected 768 dims, got {body.Embedding.Length}");
    }

    record EmbeddingResponse([property: JsonPropertyName("embedding")] float[] Embedding);
}
```

## Step 6 — The worker

`IndexWorker.cs`:

```csharp
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;

public record IndexRequested(Guid DocId);

public class IndexWorker(Channel<IndexRequested> channel, IServiceScopeFactory scopes, ILogger<IndexWorker> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await foreach (var job in channel.Reader.ReadAllAsync(stop))
        {
            try { await ProcessAsync(job.DocId, stop); }
            catch (Exception ex) { log.LogError(ex, "Indexing {DocId} failed", job.DocId); }
        }
    }

    private async Task ProcessAsync(Guid docId, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();                 // fresh DbContext per job
        var db = scope.ServiceProvider.GetRequiredService<LabDb>();
        var embedder = scope.ServiceProvider.GetRequiredService<Embedder>();

        var doc = await db.Docs.FindAsync([docId], ct);
        if (doc is null) return;

        doc.Status = Status.Indexing; doc.Error = null;
        await db.SaveChangesAsync(ct);

        try
        {
            // 1. embed everything BEFORE touching existing chunks
            var texts = Chunker.Chunk(doc.Body);
            var fresh = new List<Chunk>();
            for (var i = 0; i < texts.Count; i++)
                fresh.Add(new Chunk
                {
                    DocId = docId, Index = i, Text = texts[i],
                    Embedding = new Pgvector.Vector(await embedder.EmbedAsync($"{doc.Title}\n\n{texts[i]}", ct))
                });

            // 2. atomic swap
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Chunks.Where(c => c.DocId == docId).ExecuteDeleteAsync(ct);
            db.Chunks.AddRange(fresh);
            doc.Status = Status.Indexed; doc.ChunkCount = fresh.Count;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // unlike StudyApp, never leave the row stuck in "Indexing"
            db.ChangeTracker.Clear();
            var failed = await db.Docs.FindAsync([docId], ct);
            if (failed is not null) { failed.Status = Status.Failed; failed.Error = ex.Message; await db.SaveChangesAsync(ct); }
        }
    }
}
```

Notice the two improvements over StudyApp's worker: the **heading/title is part of the embedded
text**, and **any failure marks the row `Failed`**.

## Step 7 — Wire it up and add endpoints

`Program.cs`:

```csharp
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<LabDb>(o =>
    o.UseNpgsql("Host=localhost;Port=5434;Database=lab3;Username=postgres;Password=postgres", n => n.UseVector()));
builder.Services.AddHttpClient<Embedder>(c => { c.BaseAddress = new Uri("http://localhost:11434"); c.Timeout = TimeSpan.FromMinutes(2); });
builder.Services.AddSingleton(Channel.CreateBounded<IndexRequested>(new BoundedChannelOptions(1000)
{
    FullMode = BoundedChannelFullMode.Wait,   // back-pressure instead of dropping (try DropOldest too)
    SingleReader = true
}));
builder.Services.AddHostedService<IndexWorker>();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
    await scope.ServiceProvider.GetRequiredService<LabDb>().Database.EnsureCreatedAsync(); // lab only; use migrations for real

app.MapPost("/docs", async (NewDoc input, LabDb db, Channel<IndexRequested> queue) =>
{
    var doc = new Doc { Title = input.Title, Body = input.Body };
    db.Docs.Add(doc);
    await db.SaveChangesAsync();                       // 1. row first
    await queue.Writer.WriteAsync(new(doc.Id));        // 2. then the event
    return Results.Accepted($"/docs/{doc.Id}", new { doc.Id, doc.Status });
});

app.MapGet("/docs/{id:guid}", async (Guid id, LabDb db) =>
    await db.Docs.FindAsync(id) is { } d ? Results.Ok(new { d.Id, d.Title, Status = d.Status.ToString(), d.ChunkCount, d.Error }) : Results.NotFound());

app.Run();

record NewDoc(string Title, string Body);
```

## Step 8 — Try it

```bash
dotnet run
curl -s -X POST localhost:5000/docs -H "Content-Type: application/json" \
  -d '{"title":"Kubernetes networking","body":"Every pod gets its own IP.\n\nA Service selects pods by label and gives them a stable virtual IP.\n\nkube-proxy programs iptables so traffic to the ClusterIP reaches a pod."}'
# → 202 {"id":"…","status":"Pending"}

curl -s localhost:5000/docs/<id>     # Indexing → Indexed, chunkCount 1
```

Check the vectors in Postgres:

```bash
docker exec -it lab-pg psql -U postgres -d lab3 -c 'SELECT "Index", left("Text", 40), vector_dims("Embedding") FROM "Chunks";'
```

## Step 9 — Stretch goals

1. **Fingerprint skip:** store `SHA256(Title + Body)` on `Doc`, and skip when it hasn't changed
   (StudyApp's `IsCurrentAsync`).
2. **Pipeline version:** add `PipelineVersion` to `Chunk` and a `POST /reindex` that re-queues
   docs whose chunks are older.
3. **Search:** add `GET /search?q=` that embeds `q` and runs
   `db.Chunks.OrderBy(c => c.Embedding.CosineDistance(new Vector(q))).Take(5)`. Continue in
   [Lab 4](../../retrieval/lab-hybrid-search/).
4. **Restart test:** post 20 docs, kill the app mid-way, restart. What happens to `Pending` rows?
   Add a startup step that re-queues them.

## How StudyApp does it

| Lab | StudyApp |
|---|---|
| `Channel<IndexRequested>` with `Wait` | `Channel<DomainEvent>` with `DropOldest`, capacity 10,000 |
| Paragraph packer | Structure-aware `DocumentChunker` over typed blocks |
| Embeds title + text | Embeds text only (stores heading + text) |
| `ExecuteDeleteAsync` in a transaction | Load + `RemoveRange` in a transaction |
| Marks `Failed` on any error | Leaves `Extracting` on embedding errors |
| `EnsureCreated` | EF migrations |
