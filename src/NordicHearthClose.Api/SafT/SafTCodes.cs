using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace NordicHearthClose.Api.SafT;

/// <summary>The codes used in the file and the official code lists they map to.</summary>
public static class SafTCodes
{
    public const string ArticleGroupType = "04";
    public const string LineType = "05";
    public const string TransactionType = "11";
    public const string PaymentType = "12";
    public const string EventType = "13";

    public const string SaleLine = "SAL";
    public const string CashSale = "CASHSAL";
    public const string ZReport = "ZREP";

    /// <summary>Article group of the single zero row in a Z report without sales.</summary>
    public const string NoSalesArticleGroup = "NOSALES";

    private const string ArticleGroupPrefix = "AG-";
    private const int MaxIdLength = 35;

    public sealed record VatCode(int RateBps, string Code, string StandardCode, string Description);

    public sealed record PaymentCode(string Provider, string Code, string PredefinedId, string Description);

    public static readonly IReadOnlyList<VatCode> VatCodes =
    [
        new(1500, "15", "31", "Output VAT 15 %"),
        new(2500, "25", "3", "Output VAT 25 %"),
    ];

    public static readonly IReadOnlyList<PaymentCode> PaymentCodes =
    [
        new("demo", "DEMO", "12999", "Simulated payment (demo)"),
        new("stripe_test", "STRIPETEST", "12003", "Card payment in Stripe test mode (simulated)"),
    ];

    public static VatCode VatCodeFor(int rateBps) =>
        VatCodes.FirstOrDefault(v => v.RateBps == rateBps)
        ?? throw new SafTExportException(
            string.Create(CultureInfo.InvariantCulture, $"VAT rate {rateBps} bps has no SAF-T standard VAT code mapping."));

    public static PaymentCode PaymentCodeFor(string provider) =>
        PaymentCodes.FirstOrDefault(p => p.Provider == provider)
        ?? throw new SafTExportException($"Payment provider '{provider}' has no SAF-T payment code mapping.");

    /// <summary>
    /// Stable basicID for a category: readable when it fits in 35 characters, otherwise a hash.
    /// The prefix keeps categories apart from the other basics, whose IDs share one key.
    /// </summary>
    public static string ArticleGroupIdFor(string category)
    {
        var id = ArticleGroupPrefix + category;
        if (id.Length <= MaxIdLength && id == SafTFormat.Text(id))
        {
            return id;
        }

        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(category)));
        return ArticleGroupPrefix + hash[..(MaxIdLength - ArticleGroupPrefix.Length)];
    }
}
