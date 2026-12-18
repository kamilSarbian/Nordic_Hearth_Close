using System.Globalization;
using Microsoft.EntityFrameworkCore;
using NordicHearthClose.Api.Closing;
using NordicHearthClose.Api.Data;
using NordicHearthClose.Api.Domain;

namespace NordicHearthClose.Api.Demo;

public sealed record DemoInstanceState(DateTimeOffset LastResetAt, DateTimeOffset NextResetAt);

/// <summary>Recreates the demo instance when it is due. Safe to call from many requests at once.</summary>
public sealed class DemoResetter(
    CloseDbContext db,
    VatPolicy vatPolicy,
    TimeProvider timeProvider,
    ILogger<DemoResetter> logger)
{
    /// <summary>The state of the current instance, after a reset if one was due.</summary>
    public async Task<DemoInstanceState> EnsureCurrentAsync(CancellationToken cancellationToken)
    {
        var state = await ReadStateAsync(cancellationToken);
        if (state is not null && state.NextResetAt > timeProvider.GetUtcNow())
        {
            return state;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock({AdvisoryLocks.ClosingClass}, {AdvisoryLocks.ClosingObject})",
            cancellationToken);

        // Someone else may have reset it while this caller waited for the lock.
        state = await ReadStateAsync(cancellationToken);
        var now = TruncateToMicroseconds(timeProvider.GetUtcNow());
        if (state is not null && state.NextResetAt > now)
        {
            return state;
        }

        // Truncates the three tables; the runtime role itself may not (see the migration).
        await db.Database.ExecuteSqlAsync($"SELECT reset_demo_instance({now})", cancellationToken);
        DemoSampleDays.AddTo(db, BusinessDate.For(now), vatPolicy);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        db.ChangeTracker.Clear();

        logger.LogInformation(
            "Demo instance recreated; it was due at {DueAt}",
            state?.NextResetAt.ToString("O", CultureInfo.InvariantCulture) ?? "first start");
        return new DemoInstanceState(now, DemoSchedule.NextReset(now, firstManualCloseAt: null));
    }

    /// <summary>
    /// Null before the first reset. A demo close needs no record of its own: the first manual
    /// close since the last reset says when the instance expires.
    /// </summary>
    public async Task<DemoInstanceState?> ReadStateAsync(CancellationToken cancellationToken)
    {
        var row = await db.DemoInstances
            .AsNoTracking()
            .Select(d => new
            {
                d.LastResetAt,
                FirstManualCloseAt = db.BusinessDayCloses
                    .Where(c => c.ClosedBy == ClosedBy.Manual && c.ClosedAt >= d.LastResetAt)
                    .Min(c => (DateTimeOffset?)c.ClosedAt),
            })
            .SingleOrDefaultAsync(cancellationToken);
        return row is null
            ? null
            : new DemoInstanceState(row.LastResetAt, DemoSchedule.NextReset(row.LastResetAt, row.FirstManualCloseAt));
    }

    // PostgreSQL stores microseconds; the returned value must equal the stored one.
    private static DateTimeOffset TruncateToMicroseconds(DateTimeOffset value) =>
        new(value.UtcTicks - (value.UtcTicks % 10), TimeSpan.Zero);
}
