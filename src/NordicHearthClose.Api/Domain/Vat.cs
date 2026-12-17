using Microsoft.Extensions.Options;
using NordicHearthClose.Api.Configuration;

namespace NordicHearthClose.Api.Domain;

public readonly record struct LineVat(int RateBps, long VatAmount, long NetAmount);

/// <summary>Integer VAT arithmetic on VAT-inclusive (gross) amounts in øre.</summary>
public static class VatCalculator
{
    /// <summary>
    /// round(gross * bps / (10000 + bps)) with MidpointRounding.AwayFromZero, using only
    /// integer arithmetic (Int128 so the product cannot overflow).
    /// </summary>
    public static long VatFromGross(long gross, int rateBps)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(rateBps);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rateBps, 10_000);

        Int128 numerator = (Int128)gross * rateBps;
        Int128 denominator = 10_000 + rateBps;
        var quotient = Int128.DivRem(numerator, denominator);
        var doubledRemainder = Int128.Abs(quotient.Remainder) * 2;
        var result = quotient.Quotient;
        if (doubledRemainder >= denominator)
        {
            result += Int128.Sign(numerator);
        }

        return (long)result;
    }

    public static LineVat ForLine(long lineGross, int rateBps)
    {
        var vat = VatFromGross(lineGross, rateBps);
        return new LineVat(rateBps, vat, lineGross - vat);
    }
}

/// <summary>Resolves the VAT rate of an order line from the configured demo rule.</summary>
public sealed class VatPolicy(IOptions<VatOptions> options)
{
    public int RateFor(string orderType, string category)
    {
        var vat = options.Value;
        var trimmed = category.Trim();
        if (vat.StandardRateCategories.Exists(c => string.Equals(c.Trim(), trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            return vat.StandardRateBps!.Value;
        }

        return orderType switch
        {
            "dine_in" => vat.DineInRateBps!.Value,
            "takeaway" => vat.TakeawayRateBps!.Value,
            _ => throw new ArgumentOutOfRangeException(nameof(orderType), orderType, "Unknown order type."),
        };
    }

    public LineVat ForLine(string orderType, string category, long lineGross) =>
        VatCalculator.ForLine(lineGross, RateFor(orderType, category));
}
