using NordicHearthClose.Api.Closing;
using NordicHearthClose.Api.Domain;

namespace NordicHearthClose.Api.Demo;

/// <summary>When the demo instance is recreated. Pure: no clock, no I/O.</summary>
public static class DemoSchedule
{
    /// <summary>One hour after the automatic close.</summary>
    public static readonly TimeOnly NightlyResetTime = new(4, 0);

    public static readonly TimeSpan ResetDelayAfterClose = TimeSpan.FromMinutes(15);

    /// <summary>
    /// The next 04:00 in Oslo after the last reset, or 15 minutes after the first manual close
    /// since then, whichever comes first. The result can be in the past: the reset is overdue.
    /// </summary>
    public static DateTimeOffset NextReset(DateTimeOffset lastResetAt, DateTimeOffset? firstManualCloseAt)
    {
        var nightly = AutoCloseSchedule.NextRun(lastResetAt, NightlyResetTime, BusinessDate.Oslo);
        return firstManualCloseAt + ResetDelayAfterClose is { } afterClose && afterClose < nightly ? afterClose : nightly;
    }
}
