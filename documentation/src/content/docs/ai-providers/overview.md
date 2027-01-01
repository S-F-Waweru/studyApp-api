---
title: "Provider architecture overview"
description: "Three model roles, two wire formats, one abstraction: how StudyApp decouples its RAG logic from any specific AI vendor."
sidebar:
  order: 1
---

## The problem

AI APIs are not standardised. Ollama, OpenAI, Groq, OpenRouter, LM Studio and vLLM each
have their own (or an "OpenAI-compatible") URL scheme, request body and response shape. If
`ChatService` called Ollama directly, switching vendors would mean editing business logic.

StudyApp solves this with **ports and adapters**: Application declares *what* it needs,
Infrastructure implements *how* for each vendor format, and a thin "configured" service
picks the right adapter at runtime from saved settings.

## Three roles, deliberately separate

| Role | Interface | Used by | Why separate |
|---|---|---|---|
| **Chat** | `IChatProvider` | `ChatService` (via `IChatLlmService`) | Big model, slow, writes answers |
| **Embedding** | `IEmbeddingProvider` | Worker + `ChatService` (via `IEmbeddingService`) | Small model, fast, **must never change silently** (vectors would become incomparable) |
| **Vision** | `IVisionProvider` | `ImageCaptioner` | Multimodal model, only at indexing |

You can mix providers: chat on OpenAI, embeddings on a local Ollama, vision on Groq. Each
role has its own provider type, base URL, model and API key.

## The layers

```mermaid
flowchart TB
    subgraph App["StudyApp.Application"]
        CS["ChatService"]
        IL["IChatLlmService"]
        IE["IEmbeddingService"]
        ICP["IChatProvider"]
        IEP["IEmbeddingProvider"]
        IVP["IVisionProvider"]
        CFG["ChatModelConfig / EmbeddingModelConfig / VisionModelConfig<br/>(records)"]
    end

    subgraph Infra["StudyApp.Infrastructure/Ai"]
        CL["ConfiguredChatLlmService"]
        CE["ConfiguredEmbeddingService"]
        IC["ImageCaptioner"]
        OC["OllamaChatProvider"]
        AC["OpenAiCompatibleChatProvider"]
        OE["OllamaEmbeddingProvider"]
        AE["OpenAiCompatibleEmbeddingProvider"]
        OV["OllamaVisionProvider"]
        AV["OpenAiCompatibleVisionProvider"]
    end

    DB[("AiSettings row")]

    CS --> IL & IE
    IL -.implemented by.-> CL
    IE -.implemented by.-> CE
    CL -- "reads" --> DB
    CE -- "reads" --> DB
    IC -- "reads" --> DB
    CL -- "picks by ProviderType" --> OC & AC
    CE -- "picks by ProviderType" --> OE & AE
    IC -- "picks by ProviderType" --> OV & AV
    OC & AC -.implement.-> ICP
    OE & AE -.implement.-> IEP
    OV & AV -.implement.-> IVP
```

Two levels of interface:

1. **High-level** (`IChatLlmService`, `IEmbeddingService`): "give me a reply / an embedding."
   No config parameter, because the implementation looks it up. This is what business
   logic uses.
2. **Low-level** (`IChatProvider`, `IEmbeddingProvider`, `IVisionProvider`): "talk to *this*
   endpoint with *this* config." Each implementation knows one wire format and exposes its
   `ProviderType`.

## The contracts

```csharp
// StudyApp.Application/Chat/IChatLlmService.cs
public record ChatTurn(string Role, string Content); // "user" | "assistant"

public interface IChatLlmService
{
    Task<string> GenerateReplyAsync(string systemPrompt, IEnumerable<ChatTurn> history, string userMessage);
}

// StudyApp.Application/Ai/IChatProvider.cs
public interface IChatProvider
{
    AiProviderType ProviderType { get; }
    Task<string> GenerateReplyAsync(ChatModelConfig config, string systemPrompt, IEnumerable<ChatTurn> history, string userMessage);
    Task<List<string>> ListModelsAsync(ChatModelConfig config);
}

// StudyApp.Application/Ai/IEmbeddingProvider.cs
public interface IEmbeddingProvider
{
    AiProviderType ProviderType { get; }
    Task<float[]> EmbedAsync(EmbeddingModelConfig config, string text, CancellationToken ct = default);
}

// StudyApp.Application/Ai/IVisionProvider.cs
public interface IVisionProvider
{
    AiProviderType ProviderType { get; }
    Task<string> DescribeAsync(VisionModelConfig config, byte[] image, string contentType, string prompt,
                               CancellationToken ct = default);
}
```

Design notes:

- **Config is a parameter, not a constructor dependency.** Providers are **singletons** that
  hold only an `IHttpClientFactory`. Settings can change between two calls, and the next call
  simply passes a different config.
- `ListModelsAsync` exists so the connection tester can say "connected, but model X isn't
  pulled".
- `IChatProvider.GenerateReplyAsync` takes **no `CancellationToken`**. If the browser
  disconnects, the model call keeps running until the 5-minute timeout. Adding a token is
  a small improvement.

## The config records

```csharp
// StudyApp.Application/Ai/AiModelConfigExtensions.cs
public record ChatModelConfig(AiProviderType Provider, string BaseUrl, string? ApiKey, string Model);
public record EmbeddingModelConfig(AiProviderType Provider, string BaseUrl, string? ApiKey, string Model);
public record VisionModelConfig(AiProviderType Provider, string BaseUrl, string? ApiKey, string Model);

public static class AiModelConfigExtensions
{
    public static ChatModelConfig ToChatConfig(this AiSettings s) =>
        new(s.ChatProvider, s.ChatBaseUrl, s.ChatApiKey, s.ChatModel);

    public static EmbeddingModelConfig ToEmbeddingConfig(this AiSettings s) =>
        new(s.EmbeddingProvider, s.EmbeddingBaseUrl, s.EmbeddingApiKey, s.EmbeddingModel);

    // The optional online reader for pages the server reads badly; null = switched off.
    public static VisionModelConfig? ToPageReaderConfig(this AiSettings s) =>
        string.IsNullOrEmpty(s.VisionModel) || s.VisionBaseUrl is null
            ? null
            : new VisionModelConfig(s.VisionProvider ?? AiProviderType.OpenAiCompatible, s.VisionBaseUrl,
                s.VisionApiKey ?? AiKeys.ForHost(s.ChatApiKey, s.ChatBaseUrl, s.VisionBaseUrl), s.VisionModel);

    // Describes pictures. Falls back to the chat model only when that is Ollama.
    public static VisionModelConfig? ToVisionConfig(this AiSettings s) =>
        s.ToPageReaderConfig()
        ?? (s.ChatProvider == AiProviderType.Ollama
            ? new VisionModelConfig(s.ChatProvider, s.ChatBaseUrl, s.ChatApiKey, s.ChatModel)
            : null);
}
```

:::note[C# note: extension methods]
`this AiSettings s` makes `ToChatConfig` callable as `settings.ToChatConfig()`. Projecting
the wide settings entity into a **narrow, per-role record** means a provider only ever sees
the four values it needs.
:::

`ToVisionConfig` is a small **fallback chain**: the page reader from AI settings, then an Ollama chat
model, then nothing. An online chat service never receives pictures unless an admin chose it as the reader.
With a vision model but no vision URL or key, reuse the chat URL and key. One local Ollama
can then serve both roles.

## What's next

- [Ollama providers, line by line](../ollama/)
- [OpenAI-compatible providers, line by line](../openai-compatible/)
- [Settings & the configured services](../settings-and-configured-services/)
- [The connection tester](../connection-tester/)
- [Lab 2: build your own provider abstraction](../lab-provider-abstraction/)
