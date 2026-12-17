namespace NordicHearthClose.Api.Configuration;

/// <summary>
/// Simplified demo VAT rule, bound from the "Vat" configuration section.
/// Rates are basis points (2500 = 25 %). Values come from configuration, not code.
/// </summary>
public sealed class VatOptions
{
    public const string SectionName = "Vat";

    public int? DineInRateBps { get; set; }

    public int? TakeawayRateBps { get; set; }

    /// <summary>Rate applied to <see cref="StandardRateCategories"/> regardless of order type.</summary>
    public int? StandardRateBps { get; set; }

    /// <summary>Categories (e.g. alcohol) that always use <see cref="StandardRateBps"/>. Case-insensitive.</summary>
    public List<string> StandardRateCategories { get; set; } = [];

    public static bool IsValid(VatOptions options) =>
        IsRate(options.DineInRateBps)
        && IsRate(options.TakeawayRateBps)
        && IsRate(options.StandardRateBps)
        && options.StandardRateCategories.TrueForAll(c => !string.IsNullOrWhiteSpace(c));

    private static bool IsRate(int? bps) => bps is >= 0 and <= 10_000;
}
