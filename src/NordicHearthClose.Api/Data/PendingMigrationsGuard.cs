using Microsoft.EntityFrameworkCore;

namespace NordicHearthClose.Api.Data;

/// <summary>
/// Stops a Production start when the database is missing migrations. Registered before every
/// other hosted service, so neither the automatic close nor the HTTP server has started yet.
/// It only reads: migrations are applied by the migrate-neon workflow, never by the application.
/// </summary>
public sealed class PendingMigrationsGuard(
    IServiceScopeFactory scopeFactory,
    IHostEnvironment environment,
    ILogger<PendingMigrationsGuard> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!environment.IsProduction())
        {
            return;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CloseDbContext>();

        List<string> pending;
        try
        {
            pending = [.. await db.Database.GetPendingMigrationsAsync(cancellationToken)];
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(
                exception,
                "Startup refused: the applied migrations could not be read. Check that the database is reachable "
                + "and that its role may SELECT from __EFMigrationsHistory (docs/neon/runtime-grants.sql)");
            throw;
        }

        if (pending.Count > 0)
        {
            logger.LogError(
                "Startup refused: the database is missing {PendingMigrationCount} migration(s): {PendingMigrations}. "
                + "Run the migrate-neon workflow, then start again",
                pending.Count,
                string.Join(", ", pending));
            throw new InvalidOperationException("The database is missing migrations; see the previous log entry.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
