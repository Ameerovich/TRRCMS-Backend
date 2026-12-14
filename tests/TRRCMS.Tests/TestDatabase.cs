using Microsoft.EntityFrameworkCore;
using TRRCMS.Infrastructure.Persistence;
using Xunit;

namespace TRRCMS.Tests;

/// <summary>
/// A test that needs PostgreSQL with PostGIS. Set TRRCMS_TEST_DB to the connection string of a
/// throw-away database; without it these tests are skipped.
/// </summary>
public sealed class DatabaseFactAttribute : FactAttribute
{
    public DatabaseFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(TestDatabase.ConnectionString))
            Skip = "TRRCMS_TEST_DB is not set";
    }
}

public sealed class TestDatabase : IAsyncLifetime
{
    public static string? ConnectionString => Environment.GetEnvironmentVariable("TRRCMS_TEST_DB");

    // Test classes run in parallel and share one database, so it is migrated once per run.
    private static readonly Lazy<Task> Migration = new(MigrateAsync);

    public Task InitializeAsync() =>
        string.IsNullOrWhiteSpace(ConnectionString) ? Task.CompletedTask : Migration.Value;

    private static async Task MigrateAsync()
    {
        await using var context = new ApplicationDbContext(Options().Options);
        await context.Database.MigrateAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    public static DbContextOptionsBuilder<ApplicationDbContext> Options() =>
        new DbContextOptionsBuilder<ApplicationDbContext>().UseNpgsql(ConnectionString, npgsql =>
        {
            npgsql.UseNetTopologySuite();
            npgsql.MigrationsAssembly(typeof(ApplicationDbContext).Assembly.FullName);
        });
}
