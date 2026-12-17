using Microsoft.EntityFrameworkCore;
using NordicHearthClose.Api.Data;
using NordicHearthClose.Api.Domain;

namespace NordicHearthClose.Api.Closing;

public sealed record CloseResult(bool Created, ZReport Report, int LateTransactionCount);

/// <summary>Closes a business day once and returns the same immutable Z report on every later call.</summary>
public sealed class BusinessDayCloser(CloseDbContext db, TimeProvider timeProvider)
{
    public DateOnly TodayInOslo() => BusinessDate.For(timeProvider.GetUtcNow());

    public async Task<CloseResult> CloseAsync(DateOnly businessDate, CancellationToken cancellationToken)
    {
        CloseResult result;
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            // Exclusive per-day lock: waits for in-flight webhook inserts of this day and makes
            // concurrent closes of the same day queue up behind the first one.
            await db.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock({AdvisoryLocks.BusinessDayClass}, {businessDate.DayNumber})",
                cancellationToken);

            var existing = await db.BusinessDayCloses
                .AsNoTracking()
                .SingleOrDefaultAsync(c => c.BusinessDate == businessDate, cancellationToken);
            if (existing is not null)
            {
                await transaction.CommitAsync(cancellationToken);
                return new CloseResult(
                    false,
                    ZReportJson.Deserialize(existing.ReportJson),
                    await CountLateAsync(businessDate, cancellationToken));
            }

            // Global numbering lock, held until commit, so MAX + 1 is gap-free and unique.
            await db.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock({AdvisoryLocks.ReportNumberClass}, 0)",
                cancellationToken);
            var reportNumber = (await db.BusinessDayCloses.MaxAsync(c => (int?)c.ReportNumber, cancellationToken) ?? 0) + 1;

            var transactions = await db.SalesTransactions
                .AsNoTracking()
                .Where(t => t.BusinessDate == businessDate && !t.ReceivedAfterClose)
                .OrderBy(t => t.SucceededAt)
                .ThenBy(t => t.Id)
                .Select(t => new ReportTransaction(
                    t.OrderType,
                    t.PaymentProvider,
                    t.TotalAmount,
                    t.Lines
                        .OrderBy(l => l.Position)
                        .Select(l => new ReportLine(l.Category, l.Quantity, l.LineTotalAmount, l.VatRateBps, l.VatAmount, l.NetAmount))
                        .ToList()))
                .ToListAsync(cancellationToken);

            var report = ZReportBuilder.Build(businessDate, reportNumber, TruncateToMicroseconds(timeProvider.GetUtcNow()), transactions);

            db.BusinessDayCloses.Add(new BusinessDayClose
            {
                Id = Guid.CreateVersion7(),
                BusinessDate = businessDate,
                ReportNumber = reportNumber,
                ClosedAt = report.ClosedAt,
                TransactionCount = report.TransactionCount,
                GrossTotal = report.GrossTotal,
                ReportJson = ZReportJson.Serialize(report),
            });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            result = new CloseResult(true, report, 0);
        }

        return result;
    }

    public async Task<ZReportResponse?> GetAsync(DateOnly businessDate, CancellationToken cancellationToken)
    {
        var stored = await db.BusinessDayCloses
            .AsNoTracking()
            .Where(c => c.BusinessDate == businessDate)
            .Select(c => c.ReportJson)
            .SingleOrDefaultAsync(cancellationToken);
        if (stored is null)
        {
            return null;
        }

        return ZReportResponse.From(ZReportJson.Deserialize(stored), await CountLateAsync(businessDate, cancellationToken));
    }

    private Task<int> CountLateAsync(DateOnly businessDate, CancellationToken cancellationToken) =>
        db.SalesTransactions.CountAsync(t => t.BusinessDate == businessDate && t.ReceivedAfterClose, cancellationToken);

    // PostgreSQL stores microseconds; keep the snapshot and the column identical.
    private static DateTimeOffset TruncateToMicroseconds(DateTimeOffset value) =>
        new(value.UtcTicks - (value.UtcTicks % 10), TimeSpan.Zero);
}
