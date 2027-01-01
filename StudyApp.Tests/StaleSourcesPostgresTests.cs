using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pgvector;
using StudyApp.Application.Embeddings;
using StudyApp.Domain.Entities;
using StudyApp.Infrastructure.Persistence;
using StudyApp.Infrastructure.Repositories;

namespace StudyApp.Tests;

// Needs real Postgres (see RefreshTokenRotationPostgresTests): the InMemory provider runs neither
// ExecuteUpdate nor Npgsql's result reading, which is where this once failed.
public class StaleSourcesPostgresTests
{
    private static string? ServerConnectionString => Environment.GetEnvironmentVariable("STUDYAPP_TEST_PG");

    [SkippableFact]
    public async Task Marking_everything_stale_returns_each_source_once()
    {
        Skip.If(string.IsNullOrWhiteSpace(ServerConnectionString), "STUDYAPP_TEST_PG is not set");

        var connectionString = new NpgsqlConnectionStringBuilder(ServerConnectionString)
        {
            Database = $"studyapp_test_{Guid.NewGuid():N}"
        }.ConnectionString;
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connectionString, o => o.UseVector())
            .Options;

        await using var context = new AppDbContext(options);
        await context.MigrateAndReloadTypesAsync();
        try
        {
            var sourceId = Guid.NewGuid();
            context.VectorChunks.AddRange(Enumerable.Range(0, 3).Select(i => new VectorChunk
            {
                SourceId = sourceId, SourceType = "note", ScopeId = Guid.NewGuid(), ScopeType = "workspace",
                ChunkText = $"chunk {i}", ChunkIndex = i, PipelineVersion = ExtractionPipeline.Version,
                Embedding = new Vector(new float[AiSettings.EmbeddingDimension])
            }));
            await context.SaveChangesAsync();

            var repository = new SourceIndexStatusRepository(context);
            Assert.Empty(await repository.GetStaleSourcesAsync(ExtractionPipeline.Version, 10));

            await repository.MarkAllStaleAsync();
            Assert.Equal(("note", sourceId), Assert.Single(await repository.GetStaleSourcesAsync(ExtractionPipeline.Version, 10)));
        }
        finally
        {
            await context.Database.EnsureDeletedAsync();
        }
    }
}
