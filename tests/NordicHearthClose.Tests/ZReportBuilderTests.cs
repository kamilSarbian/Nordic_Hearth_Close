using NordicHearthClose.Api.Closing;

namespace NordicHearthClose.Tests;

public sealed class ZReportBuilderTests
{
    [Fact]
    public void Inconsistent_transaction_total_breaks_the_invariant_and_throws()
    {
        var transactions = new[]
        {
            new ReportTransaction(new DateOnly(2026, 12, 1), "dine_in", "demo", 999, [new ReportLine("Burgers", 1, 1000, 2500, 200, 800)]),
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
        Assert.Equal(0, report.LateFromEarlierDates.Count);
        Assert.Equal(0, report.LateFromEarlierDates.Gross);
        Assert.Empty(report.LateFromEarlierDates.BusinessDates);
    }

    [Fact]
    public void Transaction_from_a_later_date_cannot_be_included()
    {
        var transactions = new[]
        {
            new ReportTransaction(new DateOnly(2026, 12, 2), "dine_in", "demo", 1000, [new ReportLine("Burgers", 1, 1000, 2500, 200, 800)]),
        };

        Assert.Throws<ZReportInvariantException>(() =>
            ZReportBuilder.Build(new DateOnly(2026, 12, 1), 1, DateTimeOffset.UnixEpoch, transactions));
    }

    [Fact]
    public void Late_transactions_from_earlier_dates_are_counted_in_all_totals()
    {
        var transactions = new[]
        {
            new ReportTransaction(new DateOnly(2026, 11, 29), "takeaway", "demo", 2300, [new ReportLine("Drinks", 1, 2300, 1500, 300, 2000)]),
            new ReportTransaction(new DateOnly(2026, 11, 30), "dine_in", "demo", 1000, [new ReportLine("Burgers", 1, 1000, 2500, 200, 800)]),
            new ReportTransaction(new DateOnly(2026, 12, 1), "dine_in", "demo", 500, [new ReportLine("Burgers", 1, 500, 2500, 100, 400)]),
        };

        var report = ZReportBuilder.Build(new DateOnly(2026, 12, 1), 3, DateTimeOffset.UnixEpoch, transactions);

        Assert.Equal(3, report.TransactionCount);
        Assert.Equal(3800, report.GrossTotal);
        Assert.Equal(2, report.LateFromEarlierDates.Count);
        Assert.Equal(3300, report.LateFromEarlierDates.Gross);
        Assert.Equal([new DateOnly(2026, 11, 29), new DateOnly(2026, 11, 30)], report.LateFromEarlierDates.BusinessDates);
    }
}
