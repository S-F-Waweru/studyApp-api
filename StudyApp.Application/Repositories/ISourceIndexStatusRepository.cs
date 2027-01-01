namespace StudyApp.Application.Repositories;

public interface ISourceIndexStatusRepository
{
    Task MarkAsync(string sourceType, Guid sourceId, string status, int chunkCount = 0,
                   string? error = null, string? contentHash = null, int? pageCount = null,
                   CancellationToken ct = default);

    // Sources whose chunks were produced by an older pipeline (for the reindex job).
    Task<IReadOnlyList<(string SourceType, Guid SourceId)>> GetStaleSourcesAsync(int pipelineVersion, int take, CancellationToken ct = default);
    
    // Every vector was made by a model that is no longer the configured one.
    Task MarkAllStaleAsync(CancellationToken ct = default);

    // ISourceIndexStatusRepository additions
    Task<string?> GetContentHashAsync(string sourceType, Guid sourceId, CancellationToken ct = default);
    Task<int?> GetIndexedPipelineVersionAsync(Guid sourceId, CancellationToken ct = default);

    // Makes the next index event re-read the source even though its content is the same.
    Task ForgetContentHashAsync(string sourceType, Guid sourceId, CancellationToken ct = default);
}
