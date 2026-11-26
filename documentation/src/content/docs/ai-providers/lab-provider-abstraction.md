---
title: "Lab 2 — A swappable provider abstraction"
description: "Standalone lab: build a minimal ASP.NET Core API whose chat and embedding backends switch between Ollama and any OpenAI-compatible API by configuration, using the same strategy-via-DI pattern as StudyApp."
sidebar:
  order: 6
  label: "Lab 2 · Provider abstraction"
---

**Goal:** a minimal API with `POST /ask` and `POST /embed`, where the backend (Ollama, or an
OpenAI-compatible service such as Groq, OpenAI or LM Studio) is chosen in
`appsettings.json` with **no code change**.

**You'll practise:** interfaces as ports, multiple DI registrations resolved as
`IEnumerable<T>`, named `HttpClient`s, translating vendor errors into one exception type.

**Time:** 45–60 minutes.

## Step 1 — Project

```bash
mkdir ai-lab2 && cd ai-lab2
dotnet new web
```

## Step 2 — The ports

Create `Ai.cs`:

```csharp
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

public enum ProviderType { Ollama, OpenAiCompatible }

public record ModelConfig(ProviderType Provider, string BaseUrl, string? ApiKey, string Model);
public record ChatTurn(string Role, string Content);

public class AiOptions
{
    public ModelConfig Chat { get; set; } = new(ProviderType.Ollama, "http://localhost:11434", null, "llama3.2");
    public ModelConfig Embedding { get; set; } = new(ProviderType.Ollama, "http://localhost:11434", null, "nomic-embed-text");
}

// low-level: one wire format each
public interface IChatProvider
{
    ProviderType Type { get; }
    Task<string> ReplyAsync(ModelConfig config, string system, IReadOnlyList<ChatTurn> turns, CancellationToken ct);
}

public interface IEmbeddingProvider
{
    ProviderType Type { get; }
    Task<float[]> EmbedAsync(ModelConfig config, string text, CancellationToken ct);
}

// one exception type for "the AI backend failed" — callers catch just this
public class AiUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
```

:::note[C# note: primary constructors]
`class AiUnavailableException(string message, Exception? inner = null) : Exception(message, inner)`
declares the constructor in the class header (C# 12). StudyApp uses classic constructors,
but both are equivalent.
:::

## Step 3 — The adapters

Append to `Ai.cs`:

```csharp
public abstract class HttpProviderBase(IHttpClientFactory factory)
{
    protected async Task<T> PostAsync<T>(ModelConfig config, string path, object body, CancellationToken ct)
    {
        var client = factory.CreateClient("ai");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{config.BaseUrl.TrimEnd('/')}{path}")
        {
            Content = JsonContent.Create(body)
        };
        if (!string.IsNullOrEmpty(config.ApiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);

        try
        {
            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                throw new AiUnavailableException(
                    $"{config.Provider} at {config.BaseUrl} returned {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(ct)}");
            return (await response.Content.ReadFromJsonAsync<T>(ct))
                   ?? throw new AiUnavailableException("Empty response");
        }
        catch (HttpRequestException ex) { throw new AiUnavailableException($"Cannot reach {config.BaseUrl}", ex); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        { throw new AiUnavailableException($"{config.BaseUrl} timed out", ex); }   // the case StudyApp misses
    }

    protected static List<object> Messages(string system, IReadOnlyList<ChatTurn> turns) =>
        [new { role = "system", content = system }, .. turns.Select(t => (object)new { role = t.Role, content = t.Content })];
}

public sealed class OllamaProvider(IHttpClientFactory f) : HttpProviderBase(f), IChatProvider, IEmbeddingProvider
{
    public ProviderType Type => ProviderType.Ollama;

    public async Task<string> ReplyAsync(ModelConfig c, string system, IReadOnlyList<ChatTurn> turns, CancellationToken ct) =>
        (await PostAsync<OllamaChat>(c, "/api/chat", new { model = c.Model, stream = false, messages = Messages(system, turns) }, ct))
        .Message.Content;

    public async Task<float[]> EmbedAsync(ModelConfig c, string text, CancellationToken ct) =>
        (await PostAsync<OllamaEmbedding>(c, "/api/embeddings", new { model = c.Model, prompt = text }, ct)).Embedding;

    record OllamaChat([property: JsonPropertyName("message")] Msg Message);
    record Msg([property: JsonPropertyName("content")] string Content);
    record OllamaEmbedding([property: JsonPropertyName("embedding")] float[] Embedding);
}

public sealed class OpenAiCompatibleProvider(IHttpClientFactory f) : HttpProviderBase(f), IChatProvider, IEmbeddingProvider
{
    public ProviderType Type => ProviderType.OpenAiCompatible;

    public async Task<string> ReplyAsync(ModelConfig c, string system, IReadOnlyList<ChatTurn> turns, CancellationToken ct) =>
        (await PostAsync<Completion>(c, "/v1/chat/completions", new { model = c.Model, messages = Messages(system, turns) }, ct))
        .Choices[0].Message.Content;

    public async Task<float[]> EmbedAsync(ModelConfig c, string text, CancellationToken ct) =>
        (await PostAsync<Embeddings>(c, "/v1/embeddings", new { model = c.Model, input = text }, ct)).Data[0].Embedding;

    record Completion([property: JsonPropertyName("choices")] List<Choice> Choices);
    record Choice([property: JsonPropertyName("message")] Msg Message);
    record Msg([property: JsonPropertyName("content")] string Content);
    record Embeddings([property: JsonPropertyName("data")] List<Item> Data);
    record Item([property: JsonPropertyName("embedding")] float[] Embedding);
}
```

One class implements **both** chat and embedding for its wire format. StudyApp uses one class
per role, which is easier to read when roles diverge (vision). Both choices are fine.

## Step 4 — The configured services (strategy via DI)

Append:

```csharp
public sealed class ChatService(IEnumerable<IChatProvider> providers, Microsoft.Extensions.Options.IOptionsMonitor<AiOptions> options)
{
    public Task<string> AskAsync(string system, IReadOnlyList<ChatTurn> turns, CancellationToken ct)
    {
        var config = options.CurrentValue.Chat;                    // re-read on every call
        var provider = providers.FirstOrDefault(p => p.Type == config.Provider)
            ?? throw new AiUnavailableException($"No chat provider for {config.Provider}");
        return provider.ReplyAsync(config, system, turns, ct);
    }
}

public sealed class EmbeddingService(IEnumerable<IEmbeddingProvider> providers, Microsoft.Extensions.Options.IOptionsMonitor<AiOptions> options)
{
    public Task<float[]> EmbedAsync(string text, CancellationToken ct)
    {
        var config = options.CurrentValue.Embedding;
        var provider = providers.First(p => p.Type == config.Provider);
        return provider.EmbedAsync(config, text, ct);
    }
}
```

`IOptionsMonitor<T>.CurrentValue` reflects edits to `appsettings.json` **while the app runs**,
which is the config-file equivalent of StudyApp re-reading its `AiSettings` row per request.

## Step 5 — Wire it up

Replace `Program.cs`:

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<AiOptions>(builder.Configuration.GetSection("Ai"));
builder.Services.AddHttpClient("ai", c => c.Timeout = TimeSpan.FromMinutes(3));

// register every adapter under each interface it implements
builder.Services.AddSingleton<OllamaProvider>();
builder.Services.AddSingleton<OpenAiCompatibleProvider>();
builder.Services.AddSingleton<IChatProvider>(sp => sp.GetRequiredService<OllamaProvider>());
builder.Services.AddSingleton<IChatProvider>(sp => sp.GetRequiredService<OpenAiCompatibleProvider>());
builder.Services.AddSingleton<IEmbeddingProvider>(sp => sp.GetRequiredService<OllamaProvider>());
builder.Services.AddSingleton<IEmbeddingProvider>(sp => sp.GetRequiredService<OpenAiCompatibleProvider>());

builder.Services.AddSingleton<ChatService>();
builder.Services.AddSingleton<EmbeddingService>();

var app = builder.Build();

app.MapPost("/ask", async (AskRequest req, ChatService chat, CancellationToken ct) =>
{
    try
    {
        var answer = await chat.AskAsync("You are a concise tutor.", [new ChatTurn("user", req.Question)], ct);
        return Results.Ok(new { answer });
    }
    catch (AiUnavailableException ex) { return Results.Problem(ex.Message, statusCode: 503); }
});

app.MapPost("/embed", async (AskRequest req, EmbeddingService embeddings, CancellationToken ct) =>
{
    var vector = await embeddings.EmbedAsync(req.Question, ct);
    return Results.Ok(new { dimensions = vector.Length, preview = vector.Take(5) });
});

app.Run();

record AskRequest(string Question);
```

And `appsettings.json`:

```json
{
  "Ai": {
    "Chat":      { "Provider": "Ollama", "BaseUrl": "http://localhost:11434", "ApiKey": null, "Model": "llama3.2" },
    "Embedding": { "Provider": "Ollama", "BaseUrl": "http://localhost:11434", "ApiKey": null, "Model": "nomic-embed-text" }
  }
}
```

## Step 6 — Run and switch

```bash
dotnet run
curl -s localhost:5000/ask   -H "Content-Type: application/json" -d '{"question":"What is RAG?"}'
curl -s localhost:5000/embed -H "Content-Type: application/json" -d '{"question":"What is RAG?"}'
```

(Use the port `dotnet run` prints.) Now, **while it runs**, change `Chat` to an
OpenAI-compatible service. With Groq, for example:

```json
"Chat": { "Provider": "OpenAiCompatible", "BaseUrl": "https://api.groq.com/openai", "ApiKey": "gsk_...", "Model": "llama-3.3-70b-versatile" }
```

Save and call `/ask` again: the answer comes from Groq, with no restart. (Keep real keys in
user secrets or env vars, not in the file.)

## Step 7 — Stretch goals

1. Add `GET /test`, which lists models (`/api/tags` or `/v1/models`) and checks that the
   configured model exists, like StudyApp's `AiConnectionTester`.
2. Add a third provider (e.g. Anthropic's Messages API) without touching `ChatService`.
3. Add a dimension guard in `EmbeddingService` (`if (vector.Length != 768) throw ...`).

## How StudyApp does it

| Lab | StudyApp |
|---|---|
| `AiOptions` via `IOptionsMonitor` | `AiSettings` DB row (editable via API), seeded from `AiDefaults` |
| One adapter class per wire format | One class per **role × format** (6 classes) |
| `AiUnavailableException` (incl. timeouts) | `InvalidOperationException` (timeouts not translated) |
| 503 on provider failure | Stored as an `(Assistant unavailable: …)` chat message |
| `ChatService` / `EmbeddingService` | `ConfiguredChatLlmService` / `ConfiguredEmbeddingService` |
