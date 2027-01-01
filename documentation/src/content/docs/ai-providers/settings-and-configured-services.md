---
title: "AI settings & the configured services"
description: "Where provider configuration comes from (appsettings seed vs. the AiSettings row), how AiSettingsService validates and masks it, and how ConfiguredChatLlmService / ConfiguredEmbeddingService pick a provider on every call."
sidebar:
  order: 4
---

## Settings precedence

```mermaid
flowchart LR
    A["appsettings.json<br/>Ai section"] --> B["Ai__* environment variables<br/>(docker-compose)"]
    B --> C["AiDefaults singleton"]
    C -- "used only while<br/>no row exists" --> D{"AiSettings row<br/>in Postgres?"}
    D -- "no" --> E["BuildFromDefaults()"]
    D -- "yes" --> F["the row wins"]
    G["PUT /api/ai/settings<br/>(admin)"] --> F
```

1. `appsettings.json` → `Ai` section, overridable by `Ai__ChatBaseUrl` etc., binds into
   **`AiDefaults`**.
2. Until an admin saves settings, `AiSettingsRepository.GetAsync()` builds an *unsaved*
   `AiSettings` from those defaults.
3. Once `PUT /api/ai/settings` writes the row, **the row wins**. Changing `appsettings` or
   env vars afterwards has no effect on chat, embedding or vision models.

:::caution[Common surprise]
"I changed `Ai__ChatModel` in docker-compose and nothing happened." Once a row exists, that's
expected. Change the model in the AI settings screen, or delete the row.
:::

## `AiDefaults`

`StudyApp.Application/Ai/AiDefaults.cs` holds the seed values *and* the built-in prompt
texts:

```csharp
public class AiDefaults
{
    public string ChatBaseUrl { get; set; } = "http://localhost:11434";
    public string ChatModel { get; set; } = "gemma4:31b-cloud";
    public string EmbeddingBaseUrl { get; set; } = "http://localhost:11434";
    public string EmbeddingModel { get; set; } = "embeddinggemma:300m-qat-q4_0";

    public string Guardrails { get; set; } = """ ...answer only from excerpts, cite [S1], untrusted data... """;
    public string SystemPromptTemplate { get; set; } = """ {guardrails} ... {workspace_context} ... {retrieved_context} ... """;
}
```

`Guardrails` and `SystemPromptTemplate` double as the **reset targets**: saving `""` for
either stores `null`, and `null` means "use the built-in default".

## `AiSettingsRepository`: get with a per-request cache

`StudyApp.Infrastructure/Repositories/AiSettingsRepository.cs`

```csharp
private AiSettings? _cached;

public async Task<AiSettings> GetAsync() =>
    _cached ??= await _context.AiSettings.FirstOrDefaultAsync() ?? BuildFromDefaults();
```

Read it from right to left:

1. `FirstOrDefaultAsync()`: the single settings row, or `null`.
2. `?? BuildFromDefaults()`: no row yet → an in-memory instance from `AiDefaults`.
3. `_cached ??= ...`: assign only if `_cached` is null, then return it.

The repository is **scoped**, so the cache lives for one request (or one worker event).
During one chat message, `ConfiguredEmbeddingService`, `SystemPromptBuilder` and
`ConfiguredChatLlmService` all read settings, and only the first read hits the database.
The next request sees fresh values, which is why saved changes apply with no restart.

```csharp
public async Task UpdateAsync(AiSettings settings)
{
    settings.UpdatedAt = DateTime.UtcNow;

    if (await _context.AiSettings.AnyAsync(s => s.Id == settings.Id))
        _context.AiSettings.Update(settings);
    else
        _context.AiSettings.Add(settings);   // first save: the in-memory defaults become the row

    await _context.SaveChangesAsync();
    _cached = settings;
}
```

An **upsert**: the first save inserts the defaults-based object (with its generated `Id`),
and later saves update it.

## `AiSettingsService`: validation, merge, masking

`StudyApp.Application/Ai/AiSettingsService.cs`

### `UpdateAsync`

```csharp
public async Task<AiSettingsDto> UpdateAsync(UpdateAiSettingsRequest request)
{
    if (string.IsNullOrWhiteSpace(request.ChatBaseUrl) || string.IsNullOrWhiteSpace(request.ChatModel))
        throw new InvalidOperationException("Chat base URL and chat model are required");

    if (string.IsNullOrWhiteSpace(request.EmbeddingBaseUrl) || string.IsNullOrWhiteSpace(request.EmbeddingModel))
        throw new InvalidOperationException("Embedding base URL and embedding model are required");

    if (request.EmbeddingDimensions is int dims && dims != AiSettings.EmbeddingDimension)
        throw new InvalidOperationException(
            $"The vector column is sized vector({AiSettings.EmbeddingDimension}), so only {AiSettings.EmbeddingDimension}-dimensional embedding models work. " +
            $"Setting it to {dims} requires an EF migration on VectorChunk.Embedding first.");
```

1. Required fields. `InvalidOperationException` becomes a **400** in `AiSettingsController`.
2. The dimension guard: you can't "configure" 1,536 dimensions, because the schema decides.
   The message tells the admin what would actually be required.

```csharp
    var settings = await _repository.GetAsync();

    settings.ChatProvider = request.ChatProvider;
    settings.ChatBaseUrl = request.ChatBaseUrl.TrimEnd('/');
    settings.ChatModel = request.ChatModel;
    settings.ChatApiKey = ResolveKey(request.ChatApiKey, settings.ChatApiKey);
    settings.Guardrails = ResolveText(request.Guardrails, settings.Guardrails);
    settings.SystemPromptTemplate = ResolveText(request.SystemPromptTemplate, settings.SystemPromptTemplate);

    settings.EmbeddingProvider = request.EmbeddingProvider;
    settings.EmbeddingBaseUrl = request.EmbeddingBaseUrl.TrimEnd('/');
    settings.EmbeddingModel = request.EmbeddingModel;
    settings.EmbeddingApiKey = ResolveKey(request.EmbeddingApiKey, settings.EmbeddingApiKey);
    settings.EmbeddingDimensions = request.EmbeddingDimensions ?? AiSettings.EmbeddingDimension;

    await _repository.UpdateAsync(settings);
    return ToDto(settings);
}
```

- `TrimEnd('/')` normalises URLs once, so providers can safely do `$"{BaseUrl}/api/chat"`.
- Vision fields are **not** in the request: vision is configured only through the database
  (or inherits from chat).

### Tri-state fields: keep / clear / replace

```csharp
// null = keep, "" = clear, value = replace
private static string? ResolveKey(string? incoming, string? existing) =>
    incoming is null ? existing : incoming.Length == 0 ? null : incoming.Trim();

private static string? ResolveText(string? incoming, string? existing) =>
    incoming is null ? existing : string.IsNullOrWhiteSpace(incoming) ? null : incoming.Trim();
```

This solves a classic settings-form problem: **the server never sends the API key back**,
so the form can't re-submit it. If an empty field meant "clear", every save would wipe the
key. With three states:

| Client sends | Meaning |
|---|---|
| field omitted / `null` | keep the stored key |
| `""` | remove the key |
| `"sk-..."` | replace it |

### `ToDto` and masking

```csharp
private AiSettingsDto ToDto(AiSettings s) =>
    new(s.ChatProvider, s.ChatBaseUrl, s.ChatModel,
        !string.IsNullOrEmpty(s.ChatApiKey), Mask(s.ChatApiKey),
        s.Guardrails ?? _defaults.Guardrails,
        s.SystemPromptTemplate ?? _defaults.SystemPromptTemplate,
        s.EmbeddingProvider, s.EmbeddingBaseUrl, s.EmbeddingModel,
        !string.IsNullOrEmpty(s.EmbeddingApiKey), Mask(s.EmbeddingApiKey),
        s.EmbeddingDimensions, s.UpdatedAt);

private static string? Mask(string? key) =>
    string.IsNullOrEmpty(key) ? null : key.Length <= 4 ? "••••" : $"••••{key[^4..]}";
```

The DTO exposes `ChatApiKeySet: true` and `ChatApiKeyPreview: "••••a1b2"`, never the key.
Effective prompt texts are returned (the default if the stored one is `null`), so the editor
always shows what is actually in use.

## `ConfiguredChatLlmService`

`StudyApp.Infrastructure/Ai/ConfiguredChatLlmService.cs`

```csharp
// Reads the saved settings on every call, so changes from the UI take effect immediately — no restart.
public class ConfiguredChatLlmService : IChatLlmService
{
    private readonly IAiSettingsRepository _settings;
    private readonly IEnumerable<IChatProvider> _providers;

    public async Task<string> GenerateReplyAsync(string systemPrompt, IEnumerable<ChatTurn> history, string userMessage)
    {
        var config = (await _settings.GetAsync()).ToChatConfig();

        var provider = _providers.FirstOrDefault(p => p.ProviderType == config.Provider)
            ?? throw new InvalidOperationException($"No chat provider registered for '{config.Provider}'");

        return await provider.GenerateReplyAsync(config, systemPrompt, history, userMessage);
    }
}
```

Three steps: **load settings → project to a chat config → dispatch to the matching
provider.** `IEnumerable<IChatProvider>` contains both registered implementations. Adding an
Anthropic or Gemini provider would mean one new class, one new enum value and one new
registration, with no change here.

## `ConfiguredEmbeddingService`

`StudyApp.Infrastructure/Ai/ConfiguredEmbeddingService.cs`

```csharp
public async Task<float[]> EmbedAsync(string text, EmbeddingPurpose purpose, CancellationToken ct = default)
{
    var settings = await _settings.GetAsync();
    var config = settings.ToEmbeddingConfig();

    var provider = _providers.FirstOrDefault(p => p.ProviderType == config.Provider)
        ?? throw new InvalidOperationException($"No embedding provider registered for '{config.Provider}'");

    var embedding = await provider.EmbedAsync(config, EmbeddingPrompts.Format(config.Model, text, purpose), ct);

    if (embedding.Length != AiSettings.EmbeddingDimension)
        throw new InvalidOperationException(
            $"Embedding model '{config.Model}' returned {embedding.Length} dimensions, but the vector column is vector({AiSettings.EmbeddingDimension}). " +
            "Pick a matching embedding model in AI settings.");

    return embedding;
}
```

The same dispatch, plus a **schema guard**: a wrong-sized vector is rejected here, with a
fixable message, instead of failing later inside an `INSERT` with an obscure Postgres error.

:::caution[Embedding failures during chat]
In `ChatService.SendMessageAsync`, `_embedder.EmbedAsync(request.Content, EmbeddingPurpose.Query)` runs **outside**
the `try/catch` that wraps the chat model call. If the embedding endpoint is down, the
`InvalidOperationException` reaches `ChatController`, which maps every
`InvalidOperationException` from `SendMessage` to **404 "…not found"**. The user sees a
confusing 404 and their message is already saved without a reply. See
[Chat service](../../chat/chat-service/).
:::

## Where `ImageCaptioner` fits

`ImageCaptioner` is the vision equivalent of these services, but it **returns `null`**
instead of throwing when no provider matches or a call fails. Captioning is optional
enrichment. Covered in [Image captioning](../../indexing/image-captioning/).
