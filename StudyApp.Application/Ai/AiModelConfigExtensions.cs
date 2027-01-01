using StudyApp.Domain.Entities;
using StudyApp.Domain.Enums;

namespace StudyApp.Application.Ai;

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

    // Describes pictures. Falls back to the chat model only when that is Ollama: pictures must not reach an
    // online service just because it answers the chats.
    public static VisionModelConfig? ToVisionConfig(this AiSettings s) =>
        s.ToPageReaderConfig()
        ?? (s.ChatProvider == AiProviderType.Ollama
            ? new VisionModelConfig(s.ChatProvider, s.ChatBaseUrl, s.ChatApiKey, s.ChatModel)
            : null);
}
