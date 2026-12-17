using NordicHearthClose.Api.Closing;

namespace NordicHearthClose.Tests;

public sealed class ZReportBuilderTests
{
    [Fact]
    public void Inconsistent_transaction_total_breaks_the_invariant_and_throws()
    {
        var transactions = new[]
        {
            new ReportTransaction("dine_in", "demo", 999, [new ReportLine("Burgers", 1, 1000, 2500, 200, 800)]),
        };

        Assert.Throws<ZReportInvariantException>(() =>
            ZReportBuilder.Build(new DateOnly(2026, 12, 1), 1, DateTimeOffset.UnixEpoch, transactions));
    }

    [Fact]
    public void Empty_day_builds_a_zero_report()
    {
        var report = ZReportBuilder.Build(new DateOnly(2026, 12, 1), 7, DateTimeOffset.UnixEpoch, []);

        Assert.Equal(0, report.TransactionCount);
        Assert.Equal(0, report.GrossTotal);
        Assert.Equal(0, report.NetTotal);
        Assert.Equal(0, report.VatTotal);
        Assert.Empty(report.VatRates);
        Assert.Empty(report.Categories);
        Assert.Empty(report.OrderTypes);
        Assert.Empty(report.PaymentProviders);
    }
}
