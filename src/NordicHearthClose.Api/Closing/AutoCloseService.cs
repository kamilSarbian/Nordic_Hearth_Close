using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NordicHearthClose.Api.Configuration;
using NordicHearthClose.Api.Data;
using NordicHearthClose.Api.Domain;

namespace NordicHearthClose.Api.Closing;

/// <summary>
/// Closes finished business days automatically: once at startup (catch-up after the host slept)
/// and then every night at Closing:AutoCloseLocalTime in Europe/Oslo. A failed run is logged
/// and retried at the next run; the host never stops because of it.
/// </summary>
public sealed class AutoCloseService(
    IServiceScopeFactory scopeFactory,
    IOptions<ClosingOptions> options,
    TimeProvider timeProvider,
    AutoCloseState state,
    ILogger<AutoCloseService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.AutoCloseEnabled != true)
        {
            logger.LogInformation("Automatic close is disabled");
            return;
        }

        var localTime = options.Value.LocalTime;
        try
        {
            await RunOnceAsync(stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                var now = timeProvider.GetUtcNow();
                var next = AutoCloseSchedule.NextRun(now, localTime, BusinessDate.Oslo);
                var delay = Task.Delay(next - now, timeProvider, stoppingToken);
                state.SetWaitingUntil(next);
                logger.LogInformation("Next automatic close at {NextAutoCloseAt}", next.ToString("O", CultureInfo.InvariantCulture));
                await delay;
                state.SetWaitingUntil(null);
                await RunOnceAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host shutdown.
        }
    }

    /// <summary>
    /// Closes, in ascending order, every day in (last closed, yesterday in Oslo] that has
    /// transactions without a report. Empty days are skipped; today is never closed.
    /// </summary>
    private async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        var startedAt = timeProvider.GetUtcNow();
        var closed = new List<DateOnly>();
        DateOnly? current = null;
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CloseDbContext>();
            var closer = scope.ServiceProvider.GetRequiredService<IBusinessDayCloser>();

            var yesterday = BusinessDate.For(startedAt).AddDays(-1);
            var lastClosed = await db.BusinessDayCloses.MaxAsync(c => (DateOnly?)c.BusinessDate, cancellationToken);
            var days = await db.SalesTransactions
                .Where(t => t.ZReportNumber == null
                    && t.BusinessDate <= yesterday
                    && (lastClosed == null || t.BusinessDate > lastClosed))
                .Select(t => t.BusinessDate)
                .Distinct()
                .OrderBy(d => d)
                .ToListAsync(cancellationToken);

            foreach (var day in days)
            {
                current = day;
                var result = await closer.CloseAsync(day, ClosedBy.Auto, cancellationToken);
                switch (result.Status)
                {
                    case CloseStatus.Created:
                        closed.Add(day);
                        logger.LogInformation("Automatically closed business date {BusinessDate}", Iso(day));
                        break;
                    case CloseStatus.AlreadyClosed:
                    case CloseStatus.DayBeforeLastClose:
                        // A manual close got there first; nothing to do.
                        logger.LogInformation("Business date {BusinessDate} was already closed; skipped", Iso(day));
                        break;
                    default:
                        logger.LogWarning(
                            "Automatic close stopped at {BusinessDate}: {CloseStatus} {RelatedBusinessDate}",
                            Iso(day),
                            result.Status,
                            Iso(result.RelatedBusinessDate));
                        return;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            // Later days depend on this one (closes move forward), so stop here and retry next run.
            logger.LogError(exception, "Automatic close failed for business date {BusinessDate}", Iso(current));
        }
        finally
        {
            state.RecordRun(startedAt, closed);
        }
    }

    /// <summary>Business dates in logs are ISO 8601 whatever the host's culture.</summary>
    private static string? Iso(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
