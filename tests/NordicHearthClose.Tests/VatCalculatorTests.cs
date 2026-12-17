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

    // With 2500 and 1500 bps an exact half øre cannot occur (the fractions reduce to
    // gross/5 and 3*gross/23, odd denominators). 1200 bps (3/28) produces real halves.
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
