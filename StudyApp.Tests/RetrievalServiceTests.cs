using StudyApp.Application.Chat;
using StudyApp.Application.Repositories;
using StudyApp.Application.Retrieval;
using StudyApp.Application.Scoping;
using StudyApp.Domain.Entities;

namespace StudyApp.Tests;

public class RetrievalServiceTests
{
    private static readonly RetrievalFilter Filter = new()
    {
        WorkspaceIds = [Guid.NewGuid()], FolderIds = [], DocumentIds = [], NoteIds = [], ScribbleIds = []
    };

    [Theory]
    [InlineData(0.25, 1)] // a broad request ("summarize my notes") still gets the closest material
    [InlineData(0.18, 0)] // an unrelated question gets nothing
    public async Task When_nothing_passes_the_floor_only_near_misses_are_used(double score, int expected)
    {
        var result = await Retrieve([Hit(score)], []);

        Assert.Equal(expected, result.Chunks.Count);
    }

    [Fact]
    public async Task Near_misses_are_left_out_when_something_passes_the_floor()
    {
        var result = await Retrieve([Hit(0.50), Hit(0.25)], []);

        Assert.Single(result.Chunks);
    }

    [Fact]
    public async Task Near_misses_are_left_out_when_the_keyword_search_found_something()
    {
        var result = await Retrieve([Hit(0.25)], [Hit(0.90)]);

        Assert.Single(result.Chunks);
    }

    private static ScoredChunk Hit(double score) => new(
        new VectorChunk { Id = Guid.NewGuid(), SourceId = Guid.NewGuid(), ChunkText = "text", SourceTitle = "t" }, 1 - score);

    private static Task<RetrievalResult> Retrieve(ScoredChunk[] vector, ScoredChunk[] keyword) =>
        new RetrievalService(new FakeChunks(vector, keyword), new RetrievalOptions()).RetrieveAsync("question", [1f], Filter);

    private sealed class FakeChunks(ScoredChunk[] vector, ScoredChunk[] keyword) : IVectorChunkRepository
    {
        public Task<IReadOnlyList<ScoredChunk>> SearchVectorAsync(float[] e, RetrievalFilter f, int k, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ScoredChunk>>(vector);
        public Task<IReadOnlyList<ScoredChunk>> SearchKeywordAsync(string q, RetrievalFilter f, int k, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ScoredChunk>>(keyword);

        public Task AddRangeAsync(IEnumerable<VectorChunk> c, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteBySourceIdAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
        public Task ReplaceForSourceAsync(Guid id, IReadOnlyList<VectorChunk> c, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<VectorChunk>> GetByIdsAsync(IEnumerable<Guid> ids, CancellationToken ct) => throw new NotSupportedException();
        public Task<int> CountAsync(RetrievalFilter f, CancellationToken ct) => throw new NotSupportedException();
    }
}
