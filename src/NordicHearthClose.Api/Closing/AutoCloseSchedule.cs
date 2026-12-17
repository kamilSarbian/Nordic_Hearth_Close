namespace NordicHearthClose.Api.Closing;

/// <summary>Pure computation of the next automatic close instant. No clock, no I/O.</summary>
public static class AutoCloseSchedule
{
    /// <summary>
    /// The first instant strictly after <paramref name="now"/> at which the wall clock in
    /// <paramref name="zone"/> shows <paramref name="localTime"/>.
    /// Spring forward: a local time inside the skipped hour runs at the first valid minute after
    /// the gap. Fall back: an ambiguous local time runs once, at its first occurrence.
    /// </summary>
    public static DateTimeOffset NextRun(DateTimeOffset now, TimeOnly localTime, TimeZoneInfo zone)
    {
        var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        for (var day = localDate.AddDays(-1); ; day = day.AddDays(1))
        {
            var candidate = ToInstant(day.ToDateTime(localTime, DateTimeKind.Unspecified), zone);
            if (candidate > now)
            {
                return candidate;
            }
        }
    }

    private static DateTimeOffset ToInstant(DateTime local, TimeZoneInfo zone)
    {
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(1);
        }

        var offset = zone.IsAmbiguousTime(local)
            ? zone.GetAmbiguousTimeOffsets(local).Max() // larger offset = earlier instant = first occurrence
            : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}
