using Microsoft.EntityFrameworkCore;
using Npgsql;
using StudyApp.Domain.Entities;
using StudyApp.Infrastructure.Persistence;
using StudyApp.Infrastructure.Repositories;

namespace StudyApp.Tests;

// RotateAsync relies on Postgres row locking (a conditional UPDATE inside a transaction), which
// the InMemory provider cannot run. Opt in by pointing STUDYAPP_TEST_PG at a server, e.g.
//   docker compose up -d db
//   STUDYAPP_TEST_PG="Host=localhost;Port=5433;Username=postgres;Password=postgres" dotnet test
// Each run migrates a throwaway database and drops it afterwards.
public class RefreshTokenRotationPostgresTests
{
    private static string? ServerConnectionString => Environment.GetEnvironmentVariable("STUDYAPP_TEST_PG");

    [SkippableFact]
    public async Task Concurrent_rotations_of_one_token_have_exactly_one_winner()
    {
        Skip.If(string.IsNullOrWhiteSpace(ServerConnectionString), "STUDYAPP_TEST_PG is not set");

        var connectionString = new NpgsqlConnectionStringBuilder(ServerConnectionString)
        {
            Database = $"studyapp_test_{Guid.NewGuid():N}"
        }.ConnectionString;

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connectionString, o => o.UseVector())
            .Options;

        await using (var setup = new AppDbContext(options))
            await setup.Database.MigrateAsync();

        try
        {
            var original = new RefreshToken
            {
                UserId = Guid.NewGuid(),
                FamilyId = Guid.NewGuid(),
                TokenHash = new string('A', 64),
                ExpiresAtUtc = DateTime.UtcNow.AddDays(1)
            };
            await using (var seed = new AppDbContext(options))
            {
                seed.RefreshTokens.Add(original);
                await seed.SaveChangesAsync();
            }

            // each attempt is its own request: own context, own tracked copy, own connection
            async Task<bool> AttemptAsync(int n)
            {
                await using var ctx = new AppDbContext(options);
                var repo = new RefreshTokenRepository(ctx);
                var current = (await repo.GetByHashAsync(original.TokenHash))!;
                var replacement = new RefreshToken
                {
                    UserId = original.UserId,
                    FamilyId = original.FamilyId,
                    TokenHash = new string((char)('B' + n), 64),
                    ExpiresAtUtc = DateTime.UtcNow.AddDays(1)
                };
                return await repo.RotateAsync(current, replacement);
            }

            var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(AttemptAsync));

            Assert.Single(results, won => won);
            await using var verify = new AppDbContext(options);
            Assert.Equal(2, await verify.RefreshTokens.CountAsync()); // the original + one replacement
        }
        finally
        {
            await using var teardown = new AppDbContext(options);
            await teardown.Database.EnsureDeletedAsync();
        }
    }
}
