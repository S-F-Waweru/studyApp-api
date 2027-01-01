---
title: "OpenAI-compatible providers, line by line"
description: "The bring-your-own-key path — chat completions, models, embeddings and vision against any /v1 endpoint (OpenAI, Groq, OpenRouter, LM Studio, vLLM), and how they differ from Ollama."
sidebar:
  order: 3
---

:::note[Changed since this page was written]
All providers now send their requests through `AiHttp` (`StudyApp.Infrastructure/Ai/AiHttp.cs`) instead of repeating
the `HttpRequestMessage` and `EnsureSuccessStatusCode` steps shown below. It turns failures into clear messages
(rejected key, no credits, rate limit) and builds OpenAI-style URLs for bases with or without a version segment.
:::

The "OpenAI-compatible" API has become the common format: OpenAI itself, Groq, OpenRouter,
Together, Mistral, DeepSeek, LM Studio, vLLM and llama.cpp's server all accept it (and
Ollama does too, under `/v1`). One implementation reaches all of them. This is the
**bring-your-own-key** path.

| Endpoint | Class |
|---|---|
| `POST {base}/v1/chat/completions` | `OpenAiCompatibleChatProvider`, `OpenAiCompatibleVisionProvider` |
| `GET {base}/v1/models` | `OpenAiCompatibleChatProvider.ListModelsAsync` |
| `POST {base}/v1/embeddings` | `OpenAiCompatibleEmbeddingProvider` |

:::caution[Base URL convention]
The providers **append `/v1/...`**, so the base URL must be the server root:
`https://api.openai.com`, `https://api.groq.com/openai`, `http://localhost:1234` (LM Studio).
Entering `https://api.openai.com/v1` would produce `/v1/v1/chat/completions` and a 404.
:::

## `OpenAiCompatibleChatProvider`

The message list is built **exactly** as for Ollama: system, then history, then the user's
question. Only the transport differs:

```csharp
var client = _httpClientFactory.CreateClient("ai-chat");
using var request = new HttpRequestMessage(HttpMethod.Post, $"{config.BaseUrl}/v1/chat/completions")
{
    Content = JsonContent.Create(new { model = config.Model, messages, stream = false })
};
if (!string.IsNullOrEmpty(config.ApiKey))
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);

using var response = await client.SendAsync(request);
response.EnsureSuccessStatusCode();

var result = await response.Content.ReadFromJsonAsync<OpenAiChatResponse>();
return result?.Choices.FirstOrDefault()?.Message.Content
    ?? throw new InvalidOperationException("Empty response from the OpenAI-compatible chat endpoint");
```

The response is a list of **choices** (you can ask for several alternatives with `n`).
StudyApp takes the first:

```json
{
  "id": "chatcmpl-...",
  "choices": [ { "index": 0, "message": { "role": "assistant", "content": "..." }, "finish_reason": "stop" } ],
  "usage": { "prompt_tokens": 2104, "completion_tokens": 187, "total_tokens": 2291 }
}
```

```csharp
private record OpenAiChatResponse([property: JsonPropertyName("choices")] List<OpenAiChoice> Choices);
private record OpenAiChoice([property: JsonPropertyName("message")] OpenAiMessage Message);
private record OpenAiMessage([property: JsonPropertyName("content")] string Content);
```

`?.` chains handle every missing level: no body, no choices, or a `null` content (which some
APIs return for tool-call-only replies).

:::tip[Free improvement: log `usage`]
`usage.prompt_tokens` tells you exactly how many tokens the assembled prompt cost. Mapping
it and logging it per message is the easiest way to verify that the retrieval budget
(`MaxContextTokens`) and the `ExtractionPipeline.EstimateTokens` heuristic behave as
expected.
:::

### `ListModelsAsync`

```csharp
using var request = new HttpRequestMessage(HttpMethod.Get, $"{config.BaseUrl}/v1/models");
// ... Bearer header, SendAsync, EnsureSuccessStatusCode
var result = await response.Content.ReadFromJsonAsync<OpenAiModelsResponse>();
return result?.Data.Select(m => m.Id).OrderBy(id => id).ToList() ?? new List<string>();

private record OpenAiModelsResponse([property: JsonPropertyName("data")] List<OpenAiModel> Data);
private record OpenAiModel([property: JsonPropertyName("id")] string Id);
```

`/v1/models` answers `{ "data": [ { "id": "gpt-4o-mini", ... } ] }`. A 401 here is the quickest
way for the [connection tester](../connection-tester/) to detect a wrong API key.

## `OpenAiCompatibleEmbeddingProvider`

```csharp
using var request = new HttpRequestMessage(HttpMethod.Post, $"{config.BaseUrl}/v1/embeddings")
{
    Content = JsonContent.Create(new { model = config.Model, input = text })   // "input", not "prompt"
};
// ...
var result = await response.Content.ReadFromJsonAsync<OpenAiEmbeddingResponse>(ct);
return result?.Data.FirstOrDefault()?.Embedding
    ?? throw new InvalidOperationException("Empty embedding response from the OpenAI-compatible endpoint");

private record OpenAiEmbeddingResponse([property: JsonPropertyName("data")] List<OpenAiEmbeddingData> Data);
private record OpenAiEmbeddingData([property: JsonPropertyName("embedding")] float[] Embedding);
```

`input` can be a string **or an array**, in which case `data` holds one embedding per input,
in order. That makes batching trivial with this format.

:::caution[Dimension mismatch is the usual failure]
`text-embedding-3-small` returns **1,536** dimensions by default. StudyApp's column is
`vector(768)`, so `ConfiguredEmbeddingService` rejects it. OpenAI's v3 models accept a
`dimensions` parameter (`"dimensions": 768`) that shortens the vector. StudyApp doesn't send
it, so to use OpenAI embeddings you'd either add that field or migrate the column (and
re-embed everything).
:::

## `OpenAiCompatibleVisionProvider`

```csharp
var dataUrl = $"data:{contentType};base64,{Convert.ToBase64String(image)}";

var messages = new[]
{
    new
    {
        role = "user",
        content = new object[]
        {
            new { type = "text", text = prompt },
            new { type = "image_url", image_url = new { url = dataUrl } }
        }
    }
};
```

- The image is embedded as a **data URL** (`data:image/png;base64,...`). That's why this
  provider *does* use `contentType`, unlike Ollama.
- `content` becomes an **array of typed parts** instead of a string. `new object[] { ... }` is
  needed because the two parts are different anonymous types.
- The rest is identical to the chat provider, with `?? string.Empty` on a missing reply and
  no `try/catch` (`ImageCaptioner` absorbs failures).

## Ollama vs. OpenAI-compatible at a glance

| | Ollama | OpenAI-compatible |
|---|---|---|
| Chat URL | `/api/chat` | `/v1/chat/completions` |
| Chat reply | `message.content` | `choices[0].message.content` |
| Models | `/api/tags` → `models[].name` | `/v1/models` → `data[].id` |
| Embedding URL | `/api/embeddings` | `/v1/embeddings` |
| Embedding field | `prompt` → `embedding` | `input` → `data[0].embedding` |
| Image in message | `images: [base64]` | `content: [{type:"image_url", image_url:{url:"data:..."}}]` |
| Auth | Usually none (Bearer if proxied) | `Authorization: Bearer <key>` |
