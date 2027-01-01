using SkiaSharp;
using StudyApp.Application.Ai;
using StudyApp.Application.Repositories;
using StudyApp.Domain.Entities;
using StudyApp.Domain.Enums;

namespace StudyApp.Infrastructure.Ai;

public class AiConnectionTester : IAiConnectionTester
{
    private readonly IAiSettingsRepository _settings;
    private readonly IEnumerable<IChatProvider> _chatProviders;
    private readonly IEnumerable<IEmbeddingProvider> _embeddingProviders;
    private readonly IEnumerable<IVisionProvider> _visionProviders;

    public AiConnectionTester(
        IAiSettingsRepository settings,
        IEnumerable<IChatProvider> chatProviders,
        IEnumerable<IEmbeddingProvider> embeddingProviders,
        IEnumerable<IVisionProvider> visionProviders)
    {
        _settings = settings;
        _chatProviders = chatProviders;
        _embeddingProviders = embeddingProviders;
        _visionProviders = visionProviders;
    }

    public async Task<AiTestReport> TestAsync(TestAiRequest request)
    {
        var saved = await _settings.GetAsync();

        var chatConfig = new ChatModelConfig(
            request.ChatProvider ?? saved.ChatProvider,
            (request.ChatBaseUrl ?? saved.ChatBaseUrl).TrimEnd('/'),
            request.ChatApiKey ?? AiKeys.ForHost(saved.ChatApiKey, saved.ChatBaseUrl, request.ChatBaseUrl ?? saved.ChatBaseUrl),
            request.ChatModel ?? saved.ChatModel);

        var embeddingConfig = new EmbeddingModelConfig(
            request.EmbeddingProvider ?? saved.EmbeddingProvider,
            (request.EmbeddingBaseUrl ?? saved.EmbeddingBaseUrl).TrimEnd('/'),
            request.EmbeddingApiKey ?? AiKeys.ForHost(saved.EmbeddingApiKey, saved.EmbeddingBaseUrl, request.EmbeddingBaseUrl ?? saved.EmbeddingBaseUrl),
            request.EmbeddingModel ?? saved.EmbeddingModel);

        return new AiTestReport(await TestChatAsync(chatConfig), await TestEmbeddingsAsync(embeddingConfig),
            await TestVisionAsync(ToVisionConfig(request, saved, chatConfig)));
    }

    private static VisionModelConfig? ToVisionConfig(TestAiRequest request, AiSettings saved, ChatModelConfig chat)
    {
        var model = request.VisionModel ?? saved.VisionModel;
        var url = request.VisionBaseUrl ?? saved.VisionBaseUrl;
        if (string.IsNullOrWhiteSpace(model) || string.IsNullOrWhiteSpace(url)) return null;

        return new VisionModelConfig(request.VisionProvider ?? saved.VisionProvider ?? AiProviderType.OpenAiCompatible, url.TrimEnd('/'),
            request.VisionApiKey ?? AiKeys.ForHost(saved.VisionApiKey, saved.VisionBaseUrl ?? "", url)
                                 ?? AiKeys.ForHost(chat.ApiKey, chat.BaseUrl, url), model);
    }

    // A text-only model may accept a picture and ignore it, so the answer has to prove it was seen.
    private async Task<VisionConnectionResult?> TestVisionAsync(VisionModelConfig? config)
    {
        if (config is null) return null;
        try
        {
            var provider = _visionProviders.First(p => p.ProviderType == config.Provider);
            using var bitmap = new SKBitmap(600, 600);
            bitmap.Erase(SKColors.Red);
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);

            var answer = await provider.DescribeAsync(config, png.ToArray(), "image/png", "What colour is this picture? Answer with one word.");
            return answer.Contains("red", StringComparison.OrdinalIgnoreCase)
                ? new VisionConnectionResult(true, $"'{config.Model}' can read pictures.")
                : new VisionConnectionResult(false, $"'{config.Model}' answered, but it doesn't seem to see pictures. Choose a model with vision.");
        }
        catch (Exception ex)
        {
            return new VisionConnectionResult(false, ex.Message);
        }
    }

    private async Task<ChatConnectionResult> TestChatAsync(ChatModelConfig config)
    {
        var provider = _chatProviders.FirstOrDefault(p => p.ProviderType == config.Provider);
        if (provider is null)
            return new ChatConnectionResult(false, $"No chat provider registered for '{config.Provider}'", new List<string>(), false);

        var models = new List<string>();
        try
        {
            models = await provider.ListModelsAsync(config);
            var available = models.Any(m =>
                string.Equals(m, config.Model, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(m.Split(':')[0], config.Model, StringComparison.OrdinalIgnoreCase)); // "name" vs "name:latest"

            if (models.Count > 0 && !available)
                return new ChatConnectionResult(true, $"Connected, but '{config.Model}' isn't one of its models. Pick one from the list.", models, false);

            // listing models works without credits or model access, so ask for a real answer
            await provider.GenerateReplyAsync(config, "Reply with the single word OK.", [], "Say OK.");
            return new ChatConnectionResult(true, $"'{config.Model}' answered.", models, true);
        }
        catch (Exception ex)
        {
            return new ChatConnectionResult(false, ex.Message, models, false);
        }
    }

    private async Task<EmbeddingConnectionResult> TestEmbeddingsAsync(EmbeddingModelConfig config)
    {
        var provider = _embeddingProviders.FirstOrDefault(p => p.ProviderType == config.Provider);
        if (provider is null)
            return new EmbeddingConnectionResult(false, $"No embedding provider registered for '{config.Provider}'", null, false);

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
        catch (Exception ex)
        {
            return new EmbeddingConnectionResult(false, ex.Message, null, false);
        }
    }
}
