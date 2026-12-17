namespace NordicHearthClose.Api.Closing;

public sealed record ReportLine(string Category, int Quantity, long Gross, int VatRateBps, long Vat, long Net);

public sealed record ReportTransaction(
    DateOnly BusinessDate,
    string OrderType,
    string PaymentProvider,
    long TotalAmount,
    IReadOnlyList<ReportLine> Lines);

public sealed class ZReportInvariantException(string message) : Exception(message);

/// <summary>Pure aggregation of everything one close includes into a Z report. No I/O.</summary>
public static class ZReportBuilder
{
    public const string Currency = "NOK";

    public static ZReport Build(
        DateOnly businessDate,
        int reportNumber,
        DateTimeOffset closedAt,
        IReadOnlyList<ReportTransaction> transactions)
    {
        if (transactions.Any(t => t.BusinessDate > businessDate))
        {
            throw new ZReportInvariantException("A Z report cannot include transactions from a later business date.");
        }

        var lines = transactions.SelectMany(t => t.Lines).ToList();

        // gross_total comes from transaction totals; every breakdown comes from lines or
        // transactions independently, so the invariant below is a real cross-check.
        var grossTotal = transactions.Sum(t => t.TotalAmount);

        var vatRates = lines
            .GroupBy(l => l.VatRateBps)
            .OrderBy(g => g.Key)
            .Select(g => new VatRateTotal(g.Key, g.Sum(l => l.Gross), g.Sum(l => l.Net), g.Sum(l => l.Vat)))
            .ToList();

        var categories = lines
            .GroupBy(l => l.Category, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new CategoryTotal(g.Key, g.Sum(l => (long)l.Quantity), g.Sum(l => l.Gross)))
            .ToList();

        var orderTypes = transactions
            .GroupBy(t => t.OrderType, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new OrderTypeTotal(g.Key, g.Count(), g.Sum(t => t.TotalAmount)))
            .ToList();

        var providers = transactions
            .GroupBy(t => t.PaymentProvider, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new PaymentProviderTotal(g.Key, g.Count(), g.Sum(t => t.TotalAmount)))
            .ToList();

        var late = transactions.Where(t => t.BusinessDate < businessDate).ToList();
        var lateFromEarlierDates = new LateFromEarlierDates(
            late.Count,
            late.Sum(t => t.TotalAmount),
            late.Select(t => t.BusinessDate).Distinct().Order().ToList());

        var report = new ZReport(
            ZReportJson.SchemaVersion,
            businessDate,
            reportNumber,
            closedAt,
            Currency,
            transactions.Count,
            grossTotal,
            vatRates.Sum(r => r.Net),
            vatRates.Sum(r => r.Vat),
            vatRates,
            categories,
            orderTypes,
            providers,
            lateFromEarlierDates);

        EnsureInvariants(report);
        return report;
    }

    /// <summary>Gross by VAT rate = gross_total = gross by category = by order type = by provider.</summary>
    public static void EnsureInvariants(ZReport report)
    {
        Check(report.VatRates.Sum(r => r.Gross) == report.GrossTotal, "VAT rate gross does not sum to gross_total.");
        Check(report.Categories.Sum(c => c.Gross) == report.GrossTotal, "Category gross does not sum to gross_total.");
        Check(report.OrderTypes.Sum(o => o.Gross) == report.GrossTotal, "Order type gross does not sum to gross_total.");
        Check(report.PaymentProviders.Sum(p => p.Gross) == report.GrossTotal, "Payment provider gross does not sum to gross_total.");
        Check(report.OrderTypes.Sum(o => o.Count) == report.TransactionCount, "Order type counts do not sum to transaction_count.");
        Check(report.PaymentProviders.Sum(p => p.Count) == report.TransactionCount, "Payment provider counts do not sum to transaction_count.");
        Check(report.VatRates.All(r => r.Net + r.Vat == r.Gross), "net + vat differs from gross for a VAT rate.");
        Check(report.NetTotal + report.VatTotal == report.GrossTotal, "net_total + vat_total differs from gross_total.");
        Check(
            report.LateFromEarlierDates.Count <= report.TransactionCount
                && report.LateFromEarlierDates.Gross <= report.GrossTotal
                && report.LateFromEarlierDates.BusinessDates.All(d => d < report.BusinessDate),
            "late_from_earlier_dates is not a subset of the report.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new ZReportInvariantException(message);
        }
    }
}
