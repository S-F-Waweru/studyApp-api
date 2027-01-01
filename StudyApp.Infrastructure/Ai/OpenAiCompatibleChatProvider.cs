using System.Text.Json.Serialization;
using StudyApp.Application.Ai;
using StudyApp.Application.Chat;
using StudyApp.Domain.Enums;

namespace StudyApp.Infrastructure.Ai;

// Works with any OpenAI-style /v1/chat/completions endpoint: OpenAI, Groq, OpenRouter, LM Studio, etc. — the BYOK path.
public class OpenAiCompatibleChatProvider : IChatProvider
{
    private readonly IHttpClientFactory _httpClientFactory;

    public OpenAiCompatibleChatProvider(IHttpClientFactory httpClientFactory) => _httpClientFactory = httpClientFactory;

    public AiProviderType ProviderType => AiProviderType.OpenAiCompatible;

    public async Task<string> GenerateReplyAsync(ChatModelConfig config, string systemPrompt, IEnumerable<ChatTurn> history, string userMessage)
    {
        var messages = new List<object> { new { role = "system", content = systemPrompt } };
        messages.AddRange(history.Select(h => (object)new { role = h.Role, content = h.Content }));
        messages.Add(new { role = "user", content = userMessage });

        var result = await AiHttp.SendAsync<OpenAiChatResponse>(_httpClientFactory.CreateClient("ai-chat"),
            HttpMethod.Post, AiHttp.OpenAiUrl(config.BaseUrl, "chat/completions"), config.ApiKey, config.Model,
            new { model = config.Model, messages, stream = false });

        return result.Choices?.FirstOrDefault()?.Message?.Content
            ?? throw new InvalidOperationException("The model sent an empty answer.");
    }

    public async Task<List<string>> ListModelsAsync(ChatModelConfig config)
    {
        var result = await AiHttp.SendAsync<OpenAiModelsResponse>(_httpClientFactory.CreateClient("ai-chat"),
            HttpMethod.Get, AiHttp.OpenAiUrl(config.BaseUrl, "models"), config.ApiKey, model: null, body: null);

        // Gemini lists "models/<name>" but takes the bare name in requests
        return result.Data?.Select(m => m.Id.StartsWith("models/") ? m.Id["models/".Length..] : m.Id)
            .OrderBy(id => id).ToList() ?? new List<string>();
    }

    private record OpenAiChatResponse([property: JsonPropertyName("choices")] List<OpenAiChoice>? Choices);
    private record OpenAiChoice([property: JsonPropertyName("message")] OpenAiMessage? Message);
    private record OpenAiMessage([property: JsonPropertyName("content")] string? Content);
    private record OpenAiModelsResponse([property: JsonPropertyName("data")] List<OpenAiModel>? Data);
    private record OpenAiModel([property: JsonPropertyName("id")] string Id);
}
