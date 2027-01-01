using System.Text.Json.Serialization;
using StudyApp.Application.Ai;
using StudyApp.Application.Chat;
using StudyApp.Domain.Enums;

namespace StudyApp.Infrastructure.Ai;

public class OllamaChatProvider : IChatProvider
{
    private readonly IHttpClientFactory _httpClientFactory;

    public OllamaChatProvider(IHttpClientFactory httpClientFactory) => _httpClientFactory = httpClientFactory;

    public AiProviderType ProviderType => AiProviderType.Ollama;

    public async Task<string> GenerateReplyAsync(ChatModelConfig config, string systemPrompt, IEnumerable<ChatTurn> history, string userMessage)
    {
        var messages = new List<object> { new { role = "system", content = systemPrompt } };
        messages.AddRange(history.Select(h => (object)new { role = h.Role, content = h.Content }));
        messages.Add(new { role = "user", content = userMessage });

        var result = await AiHttp.SendAsync<OllamaChatResponse>(_httpClientFactory.CreateClient("ai-chat"),
            HttpMethod.Post, $"{config.BaseUrl}/api/chat", config.ApiKey, config.Model,
            new { model = config.Model, messages, stream = false });

        return result.Message?.Content ?? throw new InvalidOperationException("The model sent an empty answer.");
    }

    public async Task<List<string>> ListModelsAsync(ChatModelConfig config)
    {
        var result = await AiHttp.SendAsync<OllamaTagsResponse>(_httpClientFactory.CreateClient("ai-chat"),
            HttpMethod.Get, $"{config.BaseUrl}/api/tags", config.ApiKey, model: null, body: null);

        return result.Models?.Select(m => m.Name).OrderBy(n => n).ToList() ?? new List<string>();
    }

    private record OllamaChatResponse([property: JsonPropertyName("message")] OllamaMessage? Message);
    private record OllamaMessage([property: JsonPropertyName("content")] string? Content);
    private record OllamaTagsResponse([property: JsonPropertyName("models")] List<OllamaModel>? Models);
    private record OllamaModel([property: JsonPropertyName("name")] string Name);
}
