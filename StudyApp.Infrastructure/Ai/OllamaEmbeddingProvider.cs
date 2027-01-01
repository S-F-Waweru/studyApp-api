using System.Text.Json.Serialization;
using StudyApp.Application.Ai;
using StudyApp.Domain.Enums;

namespace StudyApp.Infrastructure.Ai;

public class OllamaEmbeddingProvider : IEmbeddingProvider
{
    private readonly IHttpClientFactory _httpClientFactory;

    public OllamaEmbeddingProvider(IHttpClientFactory httpClientFactory) => _httpClientFactory = httpClientFactory;

    public AiProviderType ProviderType => AiProviderType.Ollama;

    public async Task<float[]> EmbedAsync(EmbeddingModelConfig config, string text, CancellationToken ct = default)
    {
        var result = await AiHttp.SendAsync<OllamaEmbeddingResponse>(_httpClientFactory.CreateClient("ai-embeddings"),
            HttpMethod.Post, $"{config.BaseUrl}/api/embeddings", config.ApiKey, config.Model,
            new { model = config.Model, prompt = text }, ct);

        return result.Embedding ?? throw new InvalidOperationException("Empty embedding response from Ollama");
    }

    private record OllamaEmbeddingResponse([property: JsonPropertyName("embedding")] float[]? Embedding);
}
