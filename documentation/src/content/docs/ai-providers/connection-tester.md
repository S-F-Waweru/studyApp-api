---
title: "The connection tester"
description: "AiConnectionTester walked through — testing saved or unsaved settings, model availability matching, and the embedding dimension probe."
sidebar:
  order: 5
---

`POST /api/ai/test` (admin only) answers "will these settings work?" **before** you save
them. It's the AI equivalent of a database "test connection" button, and a good pattern for
any app where users plug in their own API keys.

`StudyApp.Infrastructure/Ai/AiConnectionTester.cs`

## Request: overlay unsaved values on saved ones

```csharp
// all-null body = test the currently saved settings; fill fields to test unsaved form values
public record TestAiRequest(
    AiProviderType? ChatProvider = null, string? ChatBaseUrl = null, string? ChatApiKey = null, string? ChatModel = null,
    AiProviderType? EmbeddingProvider = null, string? EmbeddingBaseUrl = null, string? EmbeddingApiKey = null, string? EmbeddingModel = null);
```

```csharp
public async Task<AiTestReport> TestAsync(TestAiRequest request)
{
    var saved = await _settings.GetAsync();

    var chatConfig = new ChatModelConfig(
        request.ChatProvider ?? saved.ChatProvider,
        (request.ChatBaseUrl ?? saved.ChatBaseUrl).TrimEnd('/'),
        request.ChatApiKey ?? saved.ChatApiKey,
        request.ChatModel ?? saved.ChatModel);

    var embeddingConfig = new EmbeddingModelConfig(
        request.EmbeddingProvider ?? saved.EmbeddingProvider,
        (request.EmbeddingBaseUrl ?? saved.EmbeddingBaseUrl).TrimEnd('/'),
        request.EmbeddingApiKey ?? saved.EmbeddingApiKey,
        request.EmbeddingModel ?? saved.EmbeddingModel);

    return new AiTestReport(await TestChatAsync(chatConfig), await TestEmbeddingsAsync(embeddingConfig));
}
```

Each field is `request ?? saved`. The form sends only what the user changed. In particular
the API key field can stay empty (`null`), so the **stored** key is used for the test
without ever being sent to the browser.

## Chat test: list models, then match

```csharp
private async Task<ChatConnectionResult> TestChatAsync(ChatModelConfig config)
{
    var provider = _chatProviders.FirstOrDefault(p => p.ProviderType == config.Provider);
    if (provider is null)
        return new ChatConnectionResult(false, $"No chat provider registered for '{config.Provider}'", new List<string>(), false);

    try
    {
        var models = await provider.ListModelsAsync(config);
        var available = models.Any(m =>
            string.Equals(m, config.Model, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(m.Split(':')[0], config.Model, StringComparison.OrdinalIgnoreCase)); // "name" vs "name:latest"

        var message = !models.Any()
            ? "Connected, but the provider reported no models."
            : available
                ? $"Connected. Model '{config.Model}' is available."
                : $"Connected, but '{config.Model}' was not found. Available: {string.Join(", ", models.Take(10))}";

        return new ChatConnectionResult(true, message, models, available);
    }
    catch (Exception ex)
    {
        return new ChatConnectionResult(false, ex.Message, new List<string>(), false);
    }
}
```

- **Listing models is cheap and proves three things at once**: the URL is reachable, the key
  is accepted, and the model exists. It generates no tokens and costs nothing.
- The `Split(':')[0]` comparison handles Ollama's tags: a user typing `llama3.2` should match
  `llama3.2:latest`.
- `Success` = "connected" and `ModelAvailable` = "the model is there" are separate flags, so
  the UI can say "connected, but pick another model" and show the list.
- `catch (Exception)` returns failures as data, never as a 500. A test endpoint should always
  answer.

## Embedding test: a real probe

```csharp
private async Task<EmbeddingConnectionResult> TestEmbeddingsAsync(EmbeddingModelConfig config)
{
    // ... provider lookup as above
    try
    {
        var embedding = await provider.EmbedAsync(config, "dimension probe");
        var matches = embedding.Length == AiSettings.EmbeddingDimension;

        var message = matches
            ? $"Connected. '{config.Model}' returned {embedding.Length} dimensions."
            : $"Connected, but '{config.Model}' returned {embedding.Length} dimensions — the vector column is vector({AiSettings.EmbeddingDimension}). " +
              "This model would require a schema migration before it can be used.";

        return new EmbeddingConnectionResult(true, message, embedding.Length, matches);
    }
    catch (Exception ex) { return new EmbeddingConnectionResult(false, ex.Message, null, false); }
}
```

There's no "list embedding models" step. It embeds the string `"dimension probe"` and checks
the **length** against the schema. That catches the single most common embedding
misconfiguration (a 1,536- or 1,024-dim model) before any document is indexed with it.

:::note[It calls providers directly]
The tester uses the low-level `IChatProvider` / `IEmbeddingProvider` rather than the
configured services, because it has to test a config that **isn't saved yet**.
:::

## Response shape

```json
{
  "isSuccess": true, "statusCode": 200,
  "data": {
    "chat":       { "success": true, "message": "Connected. Model 'llama3.2' is available.", "models": ["llama3.2:latest", "nomic-embed-text:latest"], "modelAvailable": true },
    "embeddings": { "success": true, "message": "Connected. 'nomic-embed-text' returned 768 dimensions.", "dimensions": 768, "dimensionsMatchSchema": true }
  }
}
```
