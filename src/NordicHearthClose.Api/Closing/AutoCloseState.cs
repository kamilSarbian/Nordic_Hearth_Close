namespace NordicHearthClose.Api.Closing;

public sealed record AutoCloseRun(DateTimeOffset At, IReadOnlyList<DateOnly> BusinessDates);

/// <summary>
/// In-memory record of the automatic close service (singleton). It is empty after a restart
/// until the catch-up run at startup completes.
/// </summary>
public sealed class AutoCloseState
{
    private int _completedRuns;

    public AutoCloseRun? LastRun { get; private set; }

    /// <summary>Instant the service is currently waiting for; set only after its timer exists.</summary>
    public DateTimeOffset? WaitingUntil { get; private set; }

    /// <summary>Number of finished runs, successful or not. Lets tests wait deterministically.</summary>
    public int CompletedRuns => Volatile.Read(ref _completedRuns);

    public void RecordRun(DateTimeOffset at, IReadOnlyList<DateOnly> businessDates)
    {
        LastRun = new AutoCloseRun(at, businessDates);
        Interlocked.Increment(ref _completedRuns);
    }

    public void SetWaitingUntil(DateTimeOffset? instant) => WaitingUntil = instant;
}
