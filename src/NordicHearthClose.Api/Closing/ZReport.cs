using System.Text.Json;
using System.Text.Json.Serialization;

namespace NordicHearthClose.Api.Closing;

public sealed record VatRateTotal(int RateBps, long Gross, long Net, long Vat);

public sealed record CategoryTotal(string Category, long Quantity, long Gross);

public sealed record OrderTypeTotal(string OrderType, int Count, long Gross);

public sealed record PaymentProviderTotal(string PaymentProvider, int Count, long Gross);

/// <summary>Late transactions from already closed earlier days that this report picked up.</summary>
public sealed record LateFromEarlierDates(int Count, long Gross, IReadOnlyList<DateOnly> BusinessDates);

/// <summary>
/// Immutable Z report snapshot. Totals and breakdowns cover everything the report includes:
/// the day's own transactions plus <see cref="LateFromEarlierDates"/>. Amounts are VAT-inclusive
/// øre unless named net/vat.
/// </summary>
public sealed record ZReport(
    int SchemaVersion,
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
    LateFromEarlierDates LateFromEarlierDates);

/// <summary>Transactions of this day that arrived after its close and wait for the next report.</summary>
public sealed record PendingLate(int Count, long Gross);

/// <summary>Response shape of POST close and GET z-report (documentation only; the body is written raw).</summary>
public sealed record ZReportEnvelope(ZReport Report, PendingLate PendingLate);

public static class ZReportJson
{
    /// <summary>Version of the snapshot JSON shape; bump it when fields change meaning or shape.</summary>
    public const int SchemaVersion = 1;

    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        NumberHandling = JsonNumberHandling.Strict,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <summary>
    /// Embeds the stored snapshot text verbatim, so "report" is byte-identical on every read.
    /// </summary>
    public static string Envelope(string storedReportJson, PendingLate pendingLate) =>
        $$"""{"report":{{storedReportJson}},"pending_late":{{Serialize(pendingLate)}}}""";
}
