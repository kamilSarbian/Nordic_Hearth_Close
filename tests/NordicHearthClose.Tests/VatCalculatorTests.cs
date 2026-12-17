using NordicHearthClose.Api.Domain;

namespace NordicHearthClose.Tests;

public sealed class VatCalculatorTests
{
    [Theory]
    [InlineData(21800L, 2500, 4360L)] // dine_in: gross / 5
    [InlineData(12900L, 2500, 2580L)]
    [InlineData(10900L, 1500, 1422L)] // takeaway: 1421.739... rounds up
    [InlineData(25800L, 1500, 3365L)] // 3365.217... rounds down
    [InlineData(1L, 2500, 0L)]        // 0.2
    [InlineData(3L, 2500, 1L)]        // 0.6
    [InlineData(100L, 0, 0L)]
    public void Vat_is_extracted_from_gross_with_integer_rounding(long gross, int rateBps, long expectedVat)
    {
        var line = VatCalculator.ForLine(gross, rateBps);

        Assert.Equal(expectedVat, line.VatAmount);
        Assert.Equal(gross - expectedVat, line.NetAmount);
        Assert.Equal(gross, line.VatAmount + line.NetAmount);
    }

    // Why the midpoint case uses 1200 bps:
    // VAT = gross * bps / (10000 + bps). An exact half øre needs gross * bps / (10000 + bps) = k + 1/2,
    // i.e. the reduced fraction must have an even denominator.
    //   2500 bps: 2500 / 12500 = 1/5   -> VAT = g/5;   g mod 5  is 0..4, so the fraction is 0, .2, .4, .6 or .8
    //   1500 bps: 1500 / 11500 = 3/23  -> VAT = 3g/23; 3g mod 23 is 0..22 and 23 is odd, so never exactly 23/2
    // With an odd denominator d, r/d = 1/2 would need 2r = d, impossible, so neither rate can hit a midpoint.
    //   1200 bps: 1200 / 11200 = 3/28  -> VAT = 3g/28; g = 14 gives 42/28 = 1.5, a real midpoint.
    // Rounding away from zero is therefore exercised at 1200 bps; for 2500 and 1500 the decimal
    // reference test below covers every gross amount up to 20000.
    [Theory]
    [InlineData(14L, 1200, 2L)]  // 1.5  -> 2
    [InlineData(42L, 1200, 5L)]  // 4.5  -> 5
    [InlineData(70L, 1200, 8L)]  // 7.5  -> 8
    [InlineData(-14L, 1200, -2L)] // -1.5 -> -2 (away from zero)
    public void Exact_half_ore_rounds_away_from_zero(long gross, int rateBps, long expectedVat)
    {
        Assert.Equal(expectedVat, VatCalculator.VatFromGross(gross, rateBps));
    }

    [Theory]
    [InlineData(2500)]
    [InlineData(1500)]
    [InlineData(1200)]
    public void Integer_result_matches_decimal_reference_for_every_gross_up_to_20000(int rateBps)
    {
        for (long gross = 1; gross <= 20_000; gross++)
        {
            var reference = (long)Math.Round(gross * (decimal)rateBps / (10_000 + rateBps), MidpointRounding.AwayFromZero);
            var line = VatCalculator.ForLine(gross, rateBps);

            Assert.Equal(reference, line.VatAmount);
            Assert.Equal(gross, line.VatAmount + line.NetAmount);
        }
    }

    [Fact]
    public void Large_amounts_do_not_overflow()
    {
        Assert.Equal(long.MaxValue / 5, VatCalculator.VatFromGross(long.MaxValue / 5 * 5, 2500));
    }
}
