using NordicHearthClose.Api.Closing;
using NordicHearthClose.Api.Domain;

namespace NordicHearthClose.Tests;

/// <summary>The next-run computation is pure: instant in, instant out, Europe/Oslo rules.</summary>
public sealed class AutoCloseScheduleTests
{
    private static readonly TimeOnly ThreeAm = new(3, 0);

    [Theory]
    // Ordinary winter day (CET, UTC+1): 03:00 Oslo is 02:00Z.
    [InlineData("2026-12-17T10:00:00Z", "03:00", "2026-12-18T02:00:00Z")]
    [InlineData("2026-12-17T01:59:59Z", "03:00", "2026-12-17T02:00:00Z")] // just before 03:00
    [InlineData("2026-12-17T02:00:00Z", "03:00", "2026-12-18T02:00:00Z")] // exactly 03:00: next day
    [InlineData("2026-12-17T02:00:01Z", "03:00", "2026-12-18T02:00:00Z")] // just after 03:00
    // Ordinary summer day (CEST, UTC+2).
    [InlineData("2027-06-15T12:00:00Z", "03:00", "2027-06-16T01:00:00Z")]
    // 2027-03-28 spring forward: 02:00 CET jumps to 03:00 CEST. 03:00 exists and is 01:00Z.
    [InlineData("2027-03-27T12:00:00Z", "03:00", "2027-03-28T01:00:00Z")]
    [InlineData("2027-03-28T00:59:59Z", "03:00", "2027-03-28T01:00:00Z")]
    [InlineData("2027-03-28T01:00:00Z", "03:00", "2027-03-29T01:00:00Z")]
    // 02:30 does not exist that night: runs at the first valid minute after the gap (03:00 CEST).
    [InlineData("2027-03-27T12:00:00Z", "02:30", "2027-03-28T01:00:00Z")]
    // 2027-10-31 fall back: 03:00 CEST becomes 02:00 CET. 03:00 is unambiguous and is 02:00Z.
    [InlineData("2027-10-30T12:00:00Z", "03:00", "2027-10-31T02:00:00Z")]
    [InlineData("2027-10-31T00:59:59Z", "03:00", "2027-10-31T02:00:00Z")] // 02:59:59 CEST, one wall-clock hour still to repeat
    [InlineData("2027-10-31T02:00:00Z", "03:00", "2027-11-01T02:00:00Z")]
    // 02:30 happens twice: runs once, at the first occurrence (CEST, 00:30Z), never at 01:30Z too.
    [InlineData("2027-10-30T12:00:00Z", "02:30", "2027-10-31T00:30:00Z")]
    [InlineData("2027-10-31T00:30:00Z", "02:30", "2027-11-01T01:30:00Z")]
    public void Next_run_is_the_first_instant_after_now_showing_the_local_time(string now, string localTime, string expected)
    {
        var next = AutoCloseSchedule.NextRun(
            DateTimeOffset.Parse(now, System.Globalization.CultureInfo.InvariantCulture),
            TimeOnly.Parse(localTime, System.Globalization.CultureInfo.InvariantCulture),
            BusinessDate.Oslo);

        Assert.Equal(DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), next);
        Assert.Equal(TimeSpan.Zero, next.Offset);
    }

    [Fact]
    public void Runs_across_a_year_are_one_per_local_day_and_always_in_the_future()
    {
        var now = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var expectedDate = new DateOnly(2027, 1, 1);
        for (var i = 0; i < 365; i++)
        {
            var next = AutoCloseSchedule.NextRun(now, ThreeAm, BusinessDate.Oslo);
            Assert.True(next > now);
            var local = TimeZoneInfo.ConvertTime(next, BusinessDate.Oslo).DateTime;
            Assert.Equal(expectedDate.ToDateTime(ThreeAm), local);
            expectedDate = expectedDate.AddDays(1);
            now = next;
        }
    }
}
