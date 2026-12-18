using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NordicHearthClose.Api.Data;
using NordicHearthClose.Tests.Infrastructure;
using Npgsql;

namespace NordicHearthClose.Tests;

[Collection(PostgresCollection.Name)]
public sealed class PendingMigrationsGuardTests(PostgresFixture postgres)
{
    private const string Unreachable = "Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=must-not-be-logged";

    [Fact]
    public async Task Production_start_is_refused_when_one_migration_is_missing()
    {
        var connectionString = await postgres.CreateEmptyDatabaseAsync("guard_one_missing");
        string newest;
        await using (var db = PostgresFixture.CreateDbContext(connectionString))
        {
            string[] migrations = [.. db.Database.GetMigrations()];
            newest = migrations[^1];
            await db.Database.MigrateAsync(migrations[^2]);
        }

        var logs = new CapturingLoggerProvider();

        await Assert.ThrowsAsync<InvalidOperationException>(() => StartGuard(connectionString, "Production", logs));

        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Error
            && e.Message.Contains($"missing 1 migration(s): {newest}.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Production_start_is_refused_when_the_database_is_empty()
    {
        var connectionString = await postgres.CreateEmptyDatabaseAsync("guard_empty");
        var logs = new CapturingLoggerProvider();

        await Assert.ThrowsAsync<InvalidOperationException>(() => StartGuard(connectionString, "Production", logs));

        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Error
            && e.Message.StartsWith("Startup refused: the database is missing", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Production_start_is_refused_when_the_database_is_unreachable_and_the_password_is_not_logged()
    {
        var logs = new CapturingLoggerProvider();

        await Assert.ThrowsAnyAsync<Exception>(() => StartGuard(Unreachable, "Production", logs));

        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Error
            && e.Message.StartsWith("Startup refused: the applied migrations could not be read", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Entries, e => (e.Message + e.Exception).Contains("must-not-be-logged", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Production_starts_when_every_migration_is_applied()
    {
        var logs = new CapturingLoggerProvider();

        await StartGuard(postgres.ConnectionString, "Production", logs);

        Assert.DoesNotContain(logs.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task Other_environments_do_not_touch_the_database()
    {
        await StartGuard(Unreachable, "Development", new CapturingLoggerProvider());
    }

    private static async Task StartGuard(string connectionString, string environment, CapturingLoggerProvider logs)
    {
        await using var services = new ServiceCollection()
            .AddLogging(logging => logging.AddProvider(logs))
            .AddDbContext<CloseDbContext>(options => options.UseNpgsql(connectionString))
            .AddSingleton<IHostEnvironment>(new FakeEnvironment(environment))
            .AddSingleton<PendingMigrationsGuard>()
            .BuildServiceProvider();

        await services.GetRequiredService<PendingMigrationsGuard>().StartAsync(CancellationToken.None);
    }

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "NordicHearthClose.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
