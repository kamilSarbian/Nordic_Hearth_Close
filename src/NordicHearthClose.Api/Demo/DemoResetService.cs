using System.Globalization;
using Microsoft.Extensions.Options;
using NordicHearthClose.Api.Configuration;

namespace NordicHearthClose.Api.Demo;

/// <summary>
/// Resets the demo on time while the process is awake, and at startup when a reset was missed.
/// Demo requests check as well, so a late or failed run here never serves an expired instance.
/// It sleeps until the next reset instead of polling, which would keep Neon awake.
/// </summary>
public sealed class DemoResetService(
    IServiceScopeFactory scopeFactory,
    IOptions<DemoOptions> options,
    TimeProvider timeProvider,
    ILogger<DemoResetService> logger) : BackgroundService
{
    public static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _scheduleChanged = new(0);

    /// <summary>Instant the service waits for; set only after its timer exists.</summary>
    public DateTimeOffset? WaitingUntil { get; private set; }

    /// <summary>Call after a demo close, which brings the next reset forward.</summary>
    public void ScheduleChanged() => _scheduleChanged.Release();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.Enabled != true)
        {
            return;
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var next = await EnsureCurrentAsync(stoppingToken);
                var wait = next - timeProvider.GetUtcNow();
                using var stopWaiting = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                var timer = Task.Delay(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, timeProvider, stopWaiting.Token);
                var signal = _scheduleChanged.WaitAsync(stopWaiting.Token);
                WaitingUntil = next;
                await Task.WhenAny(timer, signal);
                WaitingUntil = null;
                await stopWaiting.CancelAsync();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host shutdown.
        }
    }

    private async Task<DateTimeOffset> EnsureCurrentAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var state = await scope.ServiceProvider.GetRequiredService<DemoResetter>().EnsureCurrentAsync(cancellationToken);
            logger.LogInformation("Next demo reset at {NextDemoResetAt}", state.NextResetAt.ToString("O", CultureInfo.InvariantCulture));
            return state.NextResetAt;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(exception, "Demo reset failed; trying again in {RetryDelay}", RetryDelay);
            return timeProvider.GetUtcNow() + RetryDelay;
        }
    }
}
