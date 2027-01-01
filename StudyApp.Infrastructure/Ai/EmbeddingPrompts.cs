using StudyApp.Application.Embeddings;

namespace StudyApp.Infrastructure.Ai;

// Retrieval models are trained with a marker telling a question from a passage; leaving it out costs accuracy.
// Changing a prefix changes the vectors, so bump ExtractionPipeline.Version with it.
public static class EmbeddingPrompts
{
    public static string Format(string model, string text, EmbeddingPurpose purpose)
    {
        var query = purpose == EmbeddingPurpose.Query;

        if (model.Contains("embeddinggemma", StringComparison.OrdinalIgnoreCase))
            return (query ? "task: search result | query: " : "title: none | text: ") + text;

        if (model.Contains("nomic-embed-text", StringComparison.OrdinalIgnoreCase))
            return (query ? "search_query: " : "search_document: ") + text;

        return text;
    }
}
