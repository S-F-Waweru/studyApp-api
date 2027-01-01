---
title: "Lab 1 — Your first AI calls from C#"
description: "Standalone lab: a .NET console app that chats with a local model and ranks sentences by embedding similarity — the two primitives every AI integration is built on."
sidebar:
  order: 9
  label: "Lab 1 · First AI calls"
---

**Goal:** from an empty folder, write a console app that (1) asks a local LLM a question and
(2) embeds a few sentences and ranks them by cosine similarity to a query. These are the
two primitives behind all of StudyApp.

**Time:** 30–45 minutes.

## Prerequisites

```bash
# .NET 10 SDK
dotnet --version

# Ollama running locally (https://ollama.com), with one chat and one embedding model
ollama pull llama3.2
ollama pull nomic-embed-text
curl http://localhost:11434/api/tags     # lists the pulled models
```

## Step 1 — Create the project

```bash
mkdir ai-lab1 && cd ai-lab1
dotnet new console
```

## Step 2 — Chat with the model

Replace `Program.cs` with:

```csharp
using System.Net.Http.Json;
using System.Text.Json.Serialization;

var http = new HttpClient { BaseAddress = new Uri("http://localhost:11434"), Timeout = TimeSpan.FromMinutes(5) };

// ---------- 1. chat ----------
var chatRequest = new
{
    model = "llama3.2",
    stream = false, // one JSON response instead of a token stream
    messages = new object[]
    {
        new { role = "system", content = "You are a concise tutor. Answer in two sentences." },
        new { role = "user", content = "What is an embedding?" }
    }
};

using var chatResponse = await http.PostAsJsonAsync("/api/chat", chatRequest);
chatResponse.EnsureSuccessStatusCode();
var chat = await chatResponse.Content.ReadFromJsonAsync<ChatResponse>();
Console.WriteLine($"Model says: {chat!.Message.Content}\n");

// ---------- DTOs for the parts of the response we read ----------
record ChatResponse([property: JsonPropertyName("message")] ChatMessage Message);
record ChatMessage([property: JsonPropertyName("content")] string Content);
```

Run it with `dotnet run`. You just did what `OllamaChatProvider.GenerateReplyAsync` does:
build a `messages` list with roles, POST to `/api/chat` with `stream = false`, and read
`message.content`.

:::note[C# note]
`new { role = "system", content = "..." }` is an **anonymous type**. `System.Text.Json`
serialises its property names as-is, which is why StudyApp's providers can build request
bodies without declaring DTO classes. Responses use small `record`s with
`[JsonPropertyName]` so only the fields you need are mapped.
:::

## Step 3 — Embed and compare

Add this **above** the `record` declarations (top-level statements must come before type
declarations):

```csharp
// ---------- 2. embeddings + cosine similarity ----------
string[] passages =
[
    "A Kubernetes Service exposes a set of pods on a stable virtual IP.",
    "kube-proxy programs iptables rules so traffic reaches the right pod.",
    "Mix flour, sugar and ripe bananas, then bake for 50 minutes.",
    "Persistent volumes keep data when a pod is rescheduled.",
];
const string query = "How does traffic get to my pods?";

async Task<float[]> EmbedAsync(string text)
{
    using var response = await http.PostAsJsonAsync("/api/embeddings", new { model = "nomic-embed-text", prompt = text });
    response.EnsureSuccessStatusCode();
    var body = await response.Content.ReadFromJsonAsync<EmbeddingResponse>();
    return body!.Embedding;
}

static double Cosine(float[] a, float[] b)
{
    double dot = 0, na = 0, nb = 0;
    for (var i = 0; i < a.Length; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
    return dot / (Math.Sqrt(na) * Math.Sqrt(nb));
}

var queryVector = await EmbedAsync(query);
Console.WriteLine($"Query vector has {queryVector.Length} dimensions\n");

var ranked = new List<(string Text, double Score)>();
foreach (var passage in passages)
    ranked.Add((passage, Cosine(queryVector, await EmbedAsync(passage))));

foreach (var (text, score) in ranked.OrderByDescending(r => r.Score))
    Console.WriteLine($"{score:F3}  {text}");
```

…and add one more record at the bottom:

```csharp
record EmbeddingResponse([property: JsonPropertyName("embedding")] float[] Embedding);
```

Run again. You should see something like this (exact numbers depend on the model version):

```text
Query vector has 768 dimensions

0.721  kube-proxy programs iptables rules so traffic reaches the right pod.
0.688  A Kubernetes Service exposes a set of pods on a stable virtual IP.
0.512  Persistent volumes keep data when a pod is rescheduled.
0.391  Mix flour, sugar and ripe bananas, then bake for 50 minutes.
```

The two networking sentences win even though neither contains the words "traffic get to".
That's semantic search, and it's the whole basis of RAG retrieval.

## Step 4 — Experiment

1. **Find the threshold.** StudyApp drops vector hits below **0.55**. Where does that line
   fall in your output? Try unrelated queries and note the scores. This is how you tune
   `RetrievalOptions.MinScore` for a new embedding model.
2. **Exact terms.** Query `"iptables"`. Does the embedding still rank the kube-proxy
   sentence first? Then query an error code such as `"CS8618"` against a passage
   containing it, and see why [hybrid search](../hybrid-search-and-rrf/) exists.
3. **Build a mini RAG by hand.** Take the top 2 passages, put them in the system prompt as
   `[S1]` and `[S2]`, and ask the chat model to answer the query citing labels. You've
   just rebuilt `SystemPromptBuilder` in 10 lines.

## How StudyApp does it

| Your lab | StudyApp |
|---|---|
| `http.PostAsJsonAsync("/api/chat", …)` | `OllamaChatProvider.GenerateReplyAsync` with a named `HttpClient` from `IHttpClientFactory` |
| `EmbedAsync` | `OllamaEmbeddingProvider.EmbedAsync`, wrapped by `ConfiguredEmbeddingService` (dimension check) |
| `Cosine(...)` in C# | `embedding <=> query` computed **inside Postgres** by pgvector |
| Hard-coded model names | `AiSettings` row, editable at runtime |
| Embed passages on every run | Embed once at indexing, store in `VectorChunks` |

Next: [Chapter 2 — Stack & architecture](../../architecture/tech-stack/).
