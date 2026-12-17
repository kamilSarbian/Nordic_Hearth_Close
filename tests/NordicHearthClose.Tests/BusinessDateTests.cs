using NordicHearthClose.Api.Domain;

namespace NordicHearthClose.Tests;

public sealed class BusinessDateTests
{
    [Theory]
    [InlineData("2026-12-17T23:30:00Z", "2026-12-18")] // winter, UTC+1
    [InlineData("2026-12-17T22:59:59Z", "2026-12-17")]
    [InlineData("2026-07-01T21:59:59Z", "2026-07-01")] // summer, UTC+2
    [InlineData("2026-07-01T22:00:00Z", "2026-07-02")]
    [InlineData("2026-12-18T00:30:00+01:00", "2026-12-18")]
    public void Business_date_is_the_europe_oslo_calendar_date(string instant, string expected)
    {
        var date = BusinessDate.For(DateTimeOffset.Parse(instant, System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), date);
    }
}
