namespace StudyApp.Application.Embeddings;

public enum EmbeddingPurpose { Document, Query }

public interface IEmbeddingService
{
    Task<float[]> EmbedAsync(string text, EmbeddingPurpose purpose, CancellationToken ct = default);
}
