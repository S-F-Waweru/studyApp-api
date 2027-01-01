using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace StudyApp.Infrastructure.Persistence;

public static class MigrationExtensions
{
    // Npgsql reads the list of types when it first connects. On a new database that is before the migrations
    // create the vector extension, and every embedding write would fail until the next restart.
    public static async Task MigrateAndReloadTypesAsync(this AppDbContext context, CancellationToken ct = default)
    {
        await context.Database.MigrateAsync(ct);
        await context.Database.OpenConnectionAsync(ct);
        try
        {
            await ((NpgsqlConnection)context.Database.GetDbConnection()).ReloadTypesAsync(ct);
        }
        finally
        {
            await context.Database.CloseConnectionAsync();
        }
    }
}
