using System.Text.Json.Serialization;
using StudyApp.Application.Ai;
using StudyApp.Domain.Enums;

namespace StudyApp.Infrastructure.Ai;

public class OllamaVisionProvider : IVisionProvider
{
    private readonly IHttpClientFactory _factory;
    public OllamaVisionProvider(IHttpClientFactory factory) => _factory = factory;

    public AiProviderType ProviderType => AiProviderType.Ollama;

    public async Task<string> DescribeAsync(VisionModelConfig config, byte[] image, string contentType,
        string prompt, CancellationToken ct = default)
    {
        var client = _factory.CreateClient("ai-chat");
        var result = await AiHttp.SendAsync<OllamaVisionResponse>(client, HttpMethod.Post, $"{config.BaseUrl}/api/chat",
            config.ApiKey, config.Model, new
            {
                model = config.Model,
                stream = false,
                messages = new[] { new { role = "user", content = prompt, images = new[] { Convert.ToBase64String(image) } } }
            }, ct);
        return result.Message.Content ?? string.Empty;
    }

    private record OllamaVisionResponse([property: JsonPropertyName("message")] OllamaMessage Message);
    private record OllamaMessage([property: JsonPropertyName("content")] string Content);
}