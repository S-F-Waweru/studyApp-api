---
title: "Ollama providers, line by line"
description: "OllamaChatProvider, OllamaEmbeddingProvider and OllamaVisionProvider walked through line by line — request building, auth headers, error translation and response DTOs."
sidebar:
  order: 2
---

:::note[Changed since this page was written]
All providers now send their requests through `AiHttp` (`StudyApp.Infrastructure/Ai/AiHttp.cs`) instead of repeating
the `HttpRequestMessage` and `EnsureSuccessStatusCode` steps shown below. It turns failures into clear messages
(rejected key, no credits, rate limit) and builds OpenAI-style URLs for bases with or without a version segment.
:::

[Ollama](https://ollama.com) runs open models locally behind a small HTTP API on port
11434. StudyApp uses three endpoints:

| Endpoint | Used by | Purpose |
|---|---|---|
| `POST /api/chat` | `OllamaChatProvider`, `OllamaVisionProvider` | Chat completion (with optional images) |
| `GET /api/tags` | `OllamaChatProvider.ListModelsAsync` | List locally pulled models |
| `POST /api/embeddings` | `OllamaEmbeddingProvider` | One embedding per request |

## `OllamaChatProvider`

`StudyApp.Infrastructure/Ai/OllamaChatProvider.cs`

### Construction

```csharp
public class OllamaChatProvider : IChatProvider
{
    private readonly IHttpClientFactory _httpClientFactory;

    public OllamaChatProvider(IHttpClientFactory httpClientFactory) => _httpClientFactory = httpClientFactory;

    public AiProviderType ProviderType => AiProviderType.Ollama;
```

- The only dependency is the factory. **No URL, model or key is stored.** They arrive per call.
- `ProviderType` is how `ConfiguredChatLlmService` finds this class among all registered
  `IChatProvider`s.
- `=> _httpClientFactory = httpClientFactory;` is an expression-bodied constructor (one
  statement, no braces).

### `GenerateReplyAsync`: building the messages

```csharp
public async Task<string> GenerateReplyAsync(ChatModelConfig config, string systemPrompt, IEnumerable<ChatTurn> history, string userMessage)
{
    var messages = new List<object> { new { role = "system", content = systemPrompt } };
    messages.AddRange(history.Select(h => (object)new { role = h.Role, content = h.Content }));
    messages.Add(new { role = "user", content = userMessage });
```

1. Start the list with the **system** message: guardrails + workspace context + sources.
2. Append the **history** turns. `ChatTurn.Role` is already `"user"` or `"assistant"`. The
   `(object)` cast isn't strictly required (`IEnumerable<T>` is covariant and anonymous
   types are classes), but it makes the element type explicit.
3. Append the **current** question last.

`List<object>` of anonymous objects serialises to exactly the JSON array the API expects:
`[{ "role": "system", "content": "..." }, ...]`.

### Sending the request

```csharp
    try
    {
        var client = _httpClientFactory.CreateClient("ai-chat");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{config.BaseUrl}/api/chat")
        {
            Content = JsonContent.Create(new { model = config.Model, messages, stream = false })
        };
        if (!string.IsNullOrEmpty(config.ApiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);

        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
```

| Line | Explanation |
|---|---|
| `CreateClient("ai-chat")` | Gets a pooled client with the **5-minute timeout** configured in `Program.cs` |
| `new HttpRequestMessage(Post, $"{config.BaseUrl}/api/chat")` | An absolute URL built per call, so the base URL can change at runtime. `AiSettingsService` trims the trailing `/` when saving, so this never produces `//api` |
| `JsonContent.Create(new { model, messages, stream = false })` | Serialises the body with `System.Text.Json`. `messages` uses C#'s property-name inference: `new { messages }` means `new { messages = messages }` |
| `stream = false` | Ask Ollama for **one** JSON object instead of a stream of partial ones |
| `Authorization: Bearer` (optional) | Plain Ollama has no auth, but Ollama behind a proxy, or Ollama Cloud, may require a key, so it's sent only when configured |
| `using var request/response` | Disposes the message and response (and their content streams) when the method exits |
| `EnsureSuccessStatusCode()` | Throws `HttpRequestException` for 4xx/5xx (e.g. "model not found" is a 404) |

### Reading the response

```csharp
        var result = await response.Content.ReadFromJsonAsync<OllamaChatResponse>();
        return result?.Message.Content ?? throw new InvalidOperationException("Empty response from Ollama chat");
    }
```

Ollama answers:

```json
{ "model": "llama3.2", "message": { "role": "assistant", "content": "Services select pods by label [S1]..." }, "done": true, ... }
```

Only `message.content` is mapped, through private nested records:

```csharp
private record OllamaChatResponse([property: JsonPropertyName("message")] OllamaMessage Message);
private record OllamaMessage([property: JsonPropertyName("content")] string Content);
```

`[property: JsonPropertyName("message")]` puts the attribute on the generated **property**
(not the constructor parameter), mapping lower-case JSON names to PascalCase C# names. Unknown
JSON fields (`done`, `eval_count`, …) are ignored.

`?? throw` is a *throw expression*: if the body was `null`, fail with a clear message.

### Translating errors

```csharp
    catch (HttpRequestException ex)
    {
        throw new InvalidOperationException(
            $"Could not reach the Ollama-compatible endpoint at {config.BaseUrl} for model '{config.Model}'. " +
            "Confirm the base URL, that the endpoint is running/authorized, and that the model is pulled.", ex);
    }
}
```

This is a **deliberate contract**: every provider failure surfaces as
`InvalidOperationException` with a human-readable message. `ChatService` catches exactly
that type and stores the reply as `"(Assistant unavailable: <message>)"`, so the user sees
*why* and the conversation history stays consistent. The original exception is kept as
`InnerException` for logs.

:::caution[What is *not* caught]
A **timeout** throws `TaskCanceledException`, not `HttpRequestException`. It escapes this
`catch`, is not an `InvalidOperationException`, and so passes through `ChatService`'s
`catch` too, becoming an HTTP 500. By then the user's message has already been saved.
Catching `TaskCanceledException` here (when the caller's token wasn't cancelled) would make
timeouts behave like other provider failures.
:::

### `ListModelsAsync`

```csharp
public async Task<List<string>> ListModelsAsync(ChatModelConfig config)
{
    try
    {
        var client = _httpClientFactory.CreateClient("ai-chat");
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{config.BaseUrl}/api/tags");
        if (!string.IsNullOrEmpty(config.ApiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);

        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();

        var result = await response.Content.ReadFromJsonAsync<OllamaTagsResponse>();
        return result?.Models.Select(m => m.Name).OrderBy(n => n).ToList() ?? new List<string>();
    }
    catch (HttpRequestException ex)
    {
        throw new InvalidOperationException($"Could not list models from Ollama at {config.BaseUrl}.", ex);
    }
}

private record OllamaTagsResponse([property: JsonPropertyName("models")] List<OllamaModel> Models);
private record OllamaModel([property: JsonPropertyName("name")] string Name);
```

`/api/tags` returns `{ "models": [ { "name": "llama3.2:latest", ... } ] }`. The names are
sorted so the UI shows a stable list.

## `OllamaEmbeddingProvider`

`StudyApp.Infrastructure/Ai/OllamaEmbeddingProvider.cs`

```csharp
public async Task<float[]> EmbedAsync(EmbeddingModelConfig config, string text, CancellationToken ct = default)
{
    try
    {
        var client = _httpClientFactory.CreateClient("ai-embeddings");                 // 2-minute timeout
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{config.BaseUrl}/api/embeddings")
        {
            Content = JsonContent.Create(new { model = config.Model, prompt = text })   // "prompt", not "input"
        };
        if (!string.IsNullOrEmpty(config.ApiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);

        using var response = await client.SendAsync(request, ct);                       // cancellable
        response.EnsureSuccessStatusCode();

        var result = await response.Content.ReadFromJsonAsync<OllamaEmbeddingResponse>(ct);
        return result?.Embedding ?? throw new InvalidOperationException("Empty embedding response from Ollama");
    }
    catch (HttpRequestException ex)
    {
        throw new InvalidOperationException(
            $"Could not reach the Ollama-compatible endpoint at {config.BaseUrl} for embeddings with model '{config.Model}'.", ex);
    }
}

private record OllamaEmbeddingResponse([property: JsonPropertyName("embedding")] float[] Embedding);
```

Differences from chat:

- the `ai-embeddings` client (shorter timeout);
- the body field is **`prompt`**, the response field is **`embedding`** (a `float[]`
  deserialised directly from the JSON number array);
- a **`CancellationToken`** is passed through, so a worker shutdown stops in-flight embeds.

:::note[Legacy vs. batch endpoint]
`/api/embeddings` (singular input) is Ollama's original endpoint. Newer Ollama versions
also offer `POST /api/embed` with `"input": ["a", "b", ...]`, which returns
`"embeddings": [[...], [...]]`. Batching chunks this way would cut indexing time for large
documents substantially, because the worker currently makes one HTTP call per chunk.
:::

## `OllamaVisionProvider`

`StudyApp.Infrastructure/Ai/OllamaVisionProvider.cs`

```csharp
public async Task<string> DescribeAsync(VisionModelConfig config, byte[] image, string contentType,
    string prompt, CancellationToken ct = default)
{
    var client = _factory.CreateClient("ai-chat");
    using var request = new HttpRequestMessage(HttpMethod.Post, $"{config.BaseUrl}/api/chat")
    {
        Content = JsonContent.Create(new
        {
            model = config.Model,
            stream = false,
            messages = new[]
            {
                new { role = "user", content = prompt, images = new[] { Convert.ToBase64String(image) } }
            }
        })
    };
    if (!string.IsNullOrEmpty(config.ApiKey))
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);

    using var response = await client.SendAsync(request, ct);
    response.EnsureSuccessStatusCode();

    var result = await response.Content.ReadFromJsonAsync<OllamaVisionResponse>(cancellationToken: ct);
    return result?.Message.Content ?? string.Empty;
}
```

- The same `/api/chat` endpoint as text chat. The image rides in an **`images` array of
  base64 strings** on the user message.
- `contentType` is **ignored**: Ollama detects the format from the bytes.
- **No try/catch.** Any exception propagates to `ImageCaptioner`, which catches *everything*
  and treats captioning as best-effort.
- Returns `string.Empty` rather than throwing on an empty body. The captioner turns
  empty/whitespace into "no caption".

:::tip[Pattern to reuse]
All three classes follow one template: *create named client → build absolute URL from config
→ JSON body from an anonymous object → optional Bearer header → `SendAsync` →
`EnsureSuccessStatusCode` → map only the fields you need with private records → translate
transport errors into one exception type*. That template ports to any HTTP AI API.
:::
