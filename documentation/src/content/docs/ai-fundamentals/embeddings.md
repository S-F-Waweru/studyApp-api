---
title: "Embeddings"
description: "How text becomes a vector of numbers that captures meaning, why the dimension count is part of your database schema, and how StudyApp calls embedding models."
sidebar:
  order: 2
---

## The idea

An **embedding model** maps a piece of text to a fixed-length list of numbers, a
**vector**, such that texts with similar *meaning* end up with vectors that point in
similar directions.

```text
"How do pods talk to each other?"  →  [ 0.021, -0.113,  0.087, …, 0.004 ]   (768 numbers)
"Kubernetes service networking"    →  [ 0.019, -0.098,  0.091, …, 0.011 ]   (close)
"Banana bread recipe"              →  [-0.140,  0.052, -0.033, …, 0.120 ]   (far away)
```

Notice that the first two share almost no words but land close together. That's the power
of embeddings over keyword search: they match **meaning**, not spelling.

An embedding model is different from a chat model:

| | Chat model | Embedding model |
|---|---|---|
| Output | Text, token by token | One vector per input |
| Size | Billions of parameters | Usually 100M–1B |
| Speed | Seconds per answer | Milliseconds per chunk |
| Used in StudyApp for | Writing the answer, describing images | Indexing every chunk, embedding every question |

StudyApp's default embedding model is **`embeddinggemma:300m-qat-q4_0`** running in Ollama. It
produces **768-dimensional** vectors and reads up to 2,048 tokens per passage.

## Dimensions are a schema decision

Every embedding model has a fixed output size: 384, 768, 1,024, 1,536, 3,072… The database
column has to match it exactly. StudyApp hard-codes 768 in three places, all consistent:

```csharp
// StudyApp.Domain/Entities/AiSettings.cs
public const int EmbeddingDimension = 768;

// StudyApp.Infrastructure/Persistence/AppDbContext.cs
entity.Property(v => v.Embedding).HasColumnType("vector(768)"); // AiSettings.EmbeddingDimension
```

And at runtime, `ConfiguredEmbeddingService` refuses vectors of the wrong size before they
reach Postgres:

```csharp
if (embedding.Length != AiSettings.EmbeddingDimension)
    throw new InvalidOperationException(
        $"Embedding model '{config.Model}' returned {embedding.Length} dimensions, but the vector column is vector({AiSettings.EmbeddingDimension}). " +
        "Pick a matching embedding model in AI settings.");
```

:::tip[Design decision]
**Vectors from different models are not comparable**, even when they have the same length.
If you switch embedding models you have to **re-embed everything**. A 768-dim
`nomic-embed-text` vector and a 768-dim vector from another model live in unrelated
coordinate systems. StudyApp's re-index endpoint and pipeline version exist partly for
this ([reindexing](../../indexing/vector-storage-and-reindex/)).
:::

## Calling an embedding model

The two API formats StudyApp supports differ only in URL, field names and response shape:

```http
POST http://localhost:11434/api/embeddings        (Ollama)
{ "model": "nomic-embed-text", "prompt": "How do pods talk?" }
→ { "embedding": [0.021, -0.113, ...] }

POST https://api.openai.com/v1/embeddings         (OpenAI-compatible)
{ "model": "text-embedding-3-small", "input": "How do pods talk?" }
→ { "data": [ { "embedding": [0.021, -0.113, ...] } ] }
```

Both are wrapped behind one C# interface, `IEmbeddingProvider`
(`StudyApp.Application/Ai/IEmbeddingProvider.cs`):

```csharp
public interface IEmbeddingProvider
{
    AiProviderType ProviderType { get; }
    Task<float[]> EmbedAsync(EmbeddingModelConfig config, string text, CancellationToken ct = default);
}
```

`float[]` is the natural C# type for an embedding: 768 × 4 bytes = 3 KB per chunk.

## Where StudyApp embeds

1. **At indexing time**, once per chunk, in `EventProcessingWorker`
   ([the worker](../../indexing/worker/)).
2. **At question time**, once per chat message, in `ChatService.SendMessageAsync`
   ([chat service](../../chat/chat-service/)).

The question and the chunks **must use the same model** so they live in the same vector
space.

:::note[Asymmetric prefixes]
Some embedding models are trained with task prefixes. EmbeddingGemma expects
`task: search result | query: ` before questions and `title: none | text: ` before passages.
`EmbeddingPrompts` adds the right pair for the configured model. Changing a prefix changes every
vector, so it needs a pipeline version bump and a full re-index.
:::

## What gets embedded

The chunker produces two versions of every chunk: `Text` (the body) and `EmbedText` (the
body **with its heading path prepended**: `"Kubernetes > Networking > Services\n\n<text>"`).
The heading gives a vector context the paragraph alone might lack. A paragraph that says "it
routes traffic to pods" embeds much better when the vector also "knows" it's about Services.

:::caution[What the code actually does]
The worker currently **embeds `Text`** and **stores `EmbedText`** (which is what the model
later reads in the prompt). The heading context therefore reaches the chat model but not
the vector. Passing `EmbedText` to the embedder matches the chunker's intent. See
[the worker](../../indexing/worker/#part-5-chunk-dedupe-embed-persist-images).
:::

## Key takeaways

- An embedding is a meaning-preserving vector. Similar meaning means vectors that point the
  same way.
- The dimension is part of your **schema**. Changing models means a migration and/or a
  re-index.
- Questions and passages must be embedded by the **same** model.
