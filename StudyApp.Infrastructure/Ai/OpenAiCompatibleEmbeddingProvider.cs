using System.Text.Json.Serialization;
using StudyApp.Application.Ai;
using StudyApp.Domain.Enums;

namespace StudyApp.Infrastructure.Ai;

public class OpenAiCompatibleEmbeddingProvider : IEmbeddingProvider
{
    private readonly IHttpClientFactory _httpClientFactory;

    public OpenAiCompatibleEmbeddingProvider(IHttpClientFactory httpClientFactory) => _httpClientFactory = httpClientFactory;

    public AiProviderType ProviderType => AiProviderType.OpenAiCompatible;

    public async Task<float[]> EmbedAsync(EmbeddingModelConfig config, string text, CancellationToken ct = default)
    {
        var result = await AiHttp.SendAsync<OpenAiEmbeddingResponse>(_httpClientFactory.CreateClient("ai-embeddings"),
            HttpMethod.Post, AiHttp.OpenAiUrl(config.BaseUrl, "embeddings"), config.ApiKey, config.Model,
            new { model = config.Model, input = text }, ct);

        return result.Data?.FirstOrDefault()?.Embedding
            ?? throw new InvalidOperationException("Empty embedding response from the OpenAI-compatible endpoint");
    }

    private record OpenAiEmbeddingResponse([property: JsonPropertyName("data")] List<OpenAiEmbeddingData>? Data);
    private record OpenAiEmbeddingData([property: JsonPropertyName("embedding")] float[] Embedding);
}
