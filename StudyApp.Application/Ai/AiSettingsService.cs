using StudyApp.Application.Common;
using StudyApp.Application.Indexing;
using StudyApp.Application.Repositories;
using StudyApp.Domain.Entities;
using StudyApp.Domain.Enums;

namespace StudyApp.Application.Ai;

public class AiSettingsService : IAiSettingsService
{
    private readonly IAiSettingsRepository _repository;
    private readonly AiDefaults _defaults;

    private readonly ISourceIndexStatusRepository _index;
    private readonly IIndexReindexService _reindex;
    private readonly IOwnershipFilterBypass _ownership;

    public AiSettingsService(IAiSettingsRepository repository, AiDefaults defaults, ISourceIndexStatusRepository index,
        IIndexReindexService reindex, IOwnershipFilterBypass ownership)
    {
        _index = index;
        _reindex = reindex;
        _ownership = ownership;
        _repository = repository;
        _defaults = defaults;
    }
    
    public async Task<AiSettingsDto> GetAsync() => ToDto(await _repository.GetAsync());
    public async  Task<AiSettingsDto> UpdateAsync(UpdateAiSettingsRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.ChatBaseUrl) || string.IsNullOrWhiteSpace(request.ChatModel))
            throw new InvalidOperationException("Chat base URL and chat model are required");

        if (string.IsNullOrWhiteSpace(request.EmbeddingBaseUrl) || string.IsNullOrWhiteSpace(request.EmbeddingModel))
            throw new InvalidOperationException("Embedding base URL and embedding model are required");

        if (request.EmbeddingDimensions is int dims && dims != AiSettings.EmbeddingDimension)
            throw new InvalidOperationException(
                $"The vector column is sized vector({AiSettings.EmbeddingDimension}), so only {AiSettings.EmbeddingDimension}-dimensional embedding models work. " +
                $"Setting it to {dims} requires an EF migration on VectorChunk.Embedding first.");

        var settings = await _repository.GetAsync();
        
        RequireHttpUrl(request.ChatBaseUrl, "Chat");
        RequireHttpUrl(request.EmbeddingBaseUrl, "Embedding");

        if (!string.IsNullOrWhiteSpace(request.VisionModel)) RequireHttpUrl(request.VisionBaseUrl ?? "", "Page reader");

        var embeddingModelChanged = settings.EmbeddingModel != request.EmbeddingModel.Trim();
        var chatKey = AiKeys.ForHost(settings.ChatApiKey, settings.ChatBaseUrl, request.ChatBaseUrl);
        var embeddingKey = AiKeys.ForHost(settings.EmbeddingApiKey, settings.EmbeddingBaseUrl, request.EmbeddingBaseUrl);

        if (request.VisionModel is not null)
        {
            var off = string.IsNullOrWhiteSpace(request.VisionModel);
            var visionKey = off ? null : AiKeys.ForHost(settings.VisionApiKey, settings.VisionBaseUrl ?? "", request.VisionBaseUrl!);
            settings.VisionApiKey = off ? null : ResolveKey(request.VisionApiKey, visionKey);
            settings.VisionProvider = off ? null : request.VisionProvider ?? AiProviderType.OpenAiCompatible;
            settings.VisionBaseUrl = off ? null : request.VisionBaseUrl!.Trim().TrimEnd('/');
            settings.VisionModel = off ? null : request.VisionModel.Trim();
        }

        settings.ChatProvider = request.ChatProvider;
        settings.ChatBaseUrl = request.ChatBaseUrl.Trim().TrimEnd('/');
        settings.ChatModel = request.ChatModel.Trim();
        settings.ChatApiKey = ResolveKey(request.ChatApiKey, chatKey);
        settings.Guardrails = ResolveText(request.Guardrails, settings.Guardrails);
        settings.SystemPromptTemplate = ResolveText(request.SystemPromptTemplate, settings.SystemPromptTemplate);
        
        
        settings.EmbeddingProvider = request.EmbeddingProvider;
        settings.EmbeddingBaseUrl = request.EmbeddingBaseUrl.Trim().TrimEnd('/');
        settings.EmbeddingModel = request.EmbeddingModel.Trim();
        settings.EmbeddingApiKey = ResolveKey(request.EmbeddingApiKey, embeddingKey);
        settings.EmbeddingDimensions = request.EmbeddingDimensions ?? AiSettings.EmbeddingDimension;

        await _repository.UpdateAsync(settings);

        // vectors from different models can't be compared, so everything indexed so far is rebuilt
        if (embeddingModelChanged)
        {
            using var _ = _ownership.Suspend(); // admin-only endpoint; sources belong to every user
            await _index.MarkAllStaleAsync();
            await _reindex.ReindexStaleAsync(500);
        }

        return ToDto(settings);
    }


    private static void RequireHttpUrl(string url, string name)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new InvalidOperationException($"{name} base URL must be a full address starting with http:// or https://");
    }

    // null = keep, "" = clear, value = replace
    private static string? ResolveKey(string? incoming, string? existing) =>
        incoming is null ? existing : incoming.Length == 0 ? null : incoming.Trim();

    private static string? ResolveText(string? incoming, string? existing) =>
        incoming is null ? existing : string.IsNullOrWhiteSpace(incoming) ? null : incoming.Trim();

    private AiSettingsDto ToDto(AiSettings s) =>
        new(s.ChatProvider, s.ChatBaseUrl, s.ChatModel,
            !string.IsNullOrEmpty(s.ChatApiKey), Mask(s.ChatApiKey),
            s.Guardrails ?? _defaults.Guardrails,
            s.SystemPromptTemplate ?? _defaults.SystemPromptTemplate,
            s.EmbeddingProvider, s.EmbeddingBaseUrl, s.EmbeddingModel,
            !string.IsNullOrEmpty(s.EmbeddingApiKey), Mask(s.EmbeddingApiKey),
            s.EmbeddingDimensions, s.UpdatedAt,
            s.VisionProvider, s.VisionBaseUrl, s.VisionModel, !string.IsNullOrEmpty(s.VisionApiKey), Mask(s.VisionApiKey));

    private static string? Mask(string? key) =>
        string.IsNullOrEmpty(key) ? null : key.Length <= 4 ? "••••" : $"••••{key[^4..]}";
}