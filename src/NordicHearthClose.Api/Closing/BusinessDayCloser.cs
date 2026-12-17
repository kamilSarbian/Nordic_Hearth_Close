using Microsoft.EntityFrameworkCore;
using NordicHearthClose.Api.Data;
using NordicHearthClose.Api.Domain;

namespace NordicHearthClose.Api.Closing;

public enum CloseStatus
{
    Created,
    AlreadyClosed,
    PreviousDayNotClosed,
    DayBeforeLastClose,
}

/// <summary>
/// Outcome of a close. <see cref="Body"/> is the raw response JSON when a report exists;
/// <see cref="RelatedBusinessDate"/> is the blocking date or the last closed date for a 409.
/// </summary>
public sealed record CloseResult(CloseStatus Status, string? Body, DateOnly? RelatedBusinessDate);

/// <summary>Closing operations shared by the HTTP endpoint and the automatic close service.</summary>
public interface IBusinessDayCloser
{
    DateOnly TodayInOslo();

    Task<CloseResult> CloseAsync(DateOnly businessDate, string closedBy, CancellationToken cancellationToken);

    Task<string?> GetAsync(DateOnly businessDate, CancellationToken cancellationToken);
}

/// <summary>Closes a business day once and returns the same immutable Z report on every later call.</summary>
public sealed class BusinessDayCloser(CloseDbContext db, TimeProvider timeProvider) : IBusinessDayCloser
{
    public DateOnly TodayInOslo() => BusinessDate.For(timeProvider.GetUtcNow());

    public async Task<CloseResult> CloseAsync(DateOnly businessDate, string closedBy, CancellationToken cancellationToken)
    {
        if (closedBy is not (ClosedBy.Manual or ClosedBy.Auto))
        {
            throw new ArgumentOutOfRangeException(nameof(closedBy), closedBy, "Must be 'manual' or 'auto'.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Exclusive closing lock: no webhook insert and no other close runs until commit.
        await db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock({AdvisoryLocks.ClosingClass}, {AdvisoryLocks.ClosingObject})",
            cancellationToken);

        var existing = await db.BusinessDayCloses
            .AsNoTracking()
            .Where(c => c.BusinessDate == businessDate)
            .Select(c => c.ReportJson)
            .SingleOrDefaultAsync(cancellationToken);
        if (existing is not null)
        {
            var body = ZReportJson.Envelope(existing, await PendingLateAsync(businessDate, cancellationToken));
            await transaction.CommitAsync(cancellationToken);
            return new CloseResult(CloseStatus.AlreadyClosed, body, null);
        }

        // Closes only move forward: report numbers grow with business_date.
        var lastClosed = await db.BusinessDayCloses.MaxAsync(c => (DateOnly?)c.BusinessDate, cancellationToken);
        if (lastClosed is not null && businessDate <= lastClosed)
        {
            return new CloseResult(CloseStatus.DayBeforeLastClose, null, lastClosed);
        }

        // A day after the last close and before this one that has unreported transactions
        // must be closed first. Days without transactions never block.
        var blockingDate = await db.SalesTransactions
            .Where(t => t.ZReportNumber == null
                && t.BusinessDate < businessDate
                && (lastClosed == null || t.BusinessDate > lastClosed))
            .OrderBy(t => t.BusinessDate)
            .Select(t => (DateOnly?)t.BusinessDate)
            .FirstOrDefaultAsync(cancellationToken);
        if (blockingDate is not null)
        {
            return new CloseResult(CloseStatus.PreviousDayNotClosed, null, blockingDate);
        }

        var reportNumber = (await db.BusinessDayCloses.MaxAsync(c => (int?)c.ReportNumber, cancellationToken) ?? 0) + 1;

        // This day's transactions plus every earlier one not yet in a report. After the checks
        // above those earlier ones are all late (business_date <= last closed date), so every
        // transaction ends up in exactly one report.
        var included = await db.SalesTransactions
            .AsNoTracking()
            .Where(t => t.ZReportNumber == null && t.BusinessDate <= businessDate)
            .OrderBy(t => t.BusinessDate)
            .ThenBy(t => t.SucceededAt)
            .ThenBy(t => t.Id)
            .Select(t => new
            {
                t.Id,
                Transaction = new ReportTransaction(
                    t.BusinessDate,
                    t.OrderType,
                    t.PaymentProvider,
                    t.TotalAmount,
                    t.Lines
                        .OrderBy(l => l.Position)
                        .Select(l => new ReportLine(l.Category, l.Quantity, l.LineTotalAmount, l.VatRateBps, l.VatAmount, l.NetAmount))
                        .ToList()),
            })
            .ToListAsync(cancellationToken);

        var report = ZReportBuilder.Build(
            businessDate,
            reportNumber,
            TruncateToMicroseconds(timeProvider.GetUtcNow()),
            included.Select(i => i.Transaction).ToList());
        var reportJson = ZReportJson.Serialize(report);

        db.BusinessDayCloses.Add(new BusinessDayClose
        {
            Id = Guid.CreateVersion7(),
            BusinessDate = businessDate,
            ReportNumber = reportNumber,
            ClosedAt = report.ClosedAt,
            ClosedBy = closedBy,
            TransactionCount = report.TransactionCount,
            GrossTotal = report.GrossTotal,
            ReportJson = reportJson,
        });
        await db.SaveChangesAsync(cancellationToken);

        var includedIds = included.Select(i => i.Id).ToList();
        var assigned = await db.SalesTransactions
            .Where(t => includedIds.Contains(t.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.ZReportNumber, reportNumber), cancellationToken);
        if (assigned != includedIds.Count)
        {
            throw new ZReportInvariantException("Not every included transaction received the report number.");
        }

        await transaction.CommitAsync(cancellationToken);
        return new CloseResult(CloseStatus.Created, ZReportJson.Envelope(reportJson, new PendingLate(0, 0)), null);
    }

    /// <summary>Raw response JSON for a closed day, or null when the day is not closed.</summary>
    public async Task<string?> GetAsync(DateOnly businessDate, CancellationToken cancellationToken)
    {
        var stored = await db.BusinessDayCloses
            .AsNoTracking()
            .Where(c => c.BusinessDate == businessDate)
            .Select(c => c.ReportJson)
            .SingleOrDefaultAsync(cancellationToken);
        return stored is null
            ? null
            : ZReportJson.Envelope(stored, await PendingLateAsync(businessDate, cancellationToken));
    }

    private async Task<PendingLate> PendingLateAsync(DateOnly businessDate, CancellationToken cancellationToken)
    {
        var pending = await db.SalesTransactions
            .Where(t => t.BusinessDate == businessDate && t.ReceivedAfterClose && t.ZReportNumber == null)
            .GroupBy(_ => 1)
            .Select(g => new PendingLate(g.Count(), g.Sum(t => t.TotalAmount)))
            .SingleOrDefaultAsync(cancellationToken);
        return pending ?? new PendingLate(0, 0);
    }

    // PostgreSQL stores microseconds; keep the snapshot and the column identical.
    private static DateTimeOffset TruncateToMicroseconds(DateTimeOffset value) =>
        new(value.UtcTicks - (value.UtcTicks % 10), TimeSpan.Zero);
}
