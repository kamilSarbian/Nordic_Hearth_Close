using System.Text.Json;
using System.Text.Json.Serialization;

namespace NordicHearthClose.Api.Closing;

public sealed record VatRateTotal(int RateBps, long Gross, long Net, long Vat);

public sealed record CategoryTotal(string Category, long Quantity, long Gross);

public sealed record OrderTypeTotal(string OrderType, int Count, long Gross);

public sealed record PaymentProviderTotal(string PaymentProvider, int Count, long Gross);

/// <summary>Immutable Z report snapshot. All amounts are VAT-inclusive øre unless named net/vat.</summary>
public sealed record ZReport(
    DateOnly BusinessDate,
    int ReportNumber,
    DateTimeOffset ClosedAt,
    string Currency,
    int TransactionCount,
    long GrossTotal,
    long NetTotal,
    long VatTotal,
    IReadOnlyList<VatRateTotal> VatRates,
    IReadOnlyList<CategoryTotal> Categories,
    IReadOnlyList<OrderTypeTotal> OrderTypes,
    IReadOnlyList<PaymentProviderTotal> PaymentProviders);

/// <summary>The stored snapshot plus the live count of transactions that arrived after the close.</summary>
public sealed record ZReportResponse(
    DateOnly BusinessDate,
    int ReportNumber,
    DateTimeOffset ClosedAt,
    string Currency,
    int TransactionCount,
    long GrossTotal,
    long NetTotal,
    long VatTotal,
    IReadOnlyList<VatRateTotal> VatRates,
    IReadOnlyList<CategoryTotal> Categories,
    IReadOnlyList<OrderTypeTotal> OrderTypes,
    IReadOnlyList<PaymentProviderTotal> PaymentProviders,
    int LateTransactionCount)
{
    public static ZReportResponse From(ZReport report, int lateTransactionCount) => new(
        report.BusinessDate,
        report.ReportNumber,
        report.ClosedAt,
        report.Currency,
        report.TransactionCount,
        report.GrossTotal,
        report.NetTotal,
        report.VatTotal,
        report.VatRates,
        report.Categories,
        report.OrderTypes,
        report.PaymentProviders,
        lateTransactionCount);
}

public static class ZReportJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        NumberHandling = JsonNumberHandling.Strict,
    };

    public static string Serialize(ZReport report) => JsonSerializer.Serialize(report, Options);

    public static ZReport Deserialize(string json) =>
        JsonSerializer.Deserialize<ZReport>(json, Options)
        ?? throw new InvalidOperationException("Stored Z report is empty.");
}
