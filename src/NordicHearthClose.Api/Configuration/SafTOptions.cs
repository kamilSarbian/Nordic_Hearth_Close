namespace NordicHearthClose.Api.Configuration;

/// <summary>SAF-T article group mapping, bound from the "SafT" configuration section.</summary>
public sealed class SafTOptions
{
    public const string SectionName = "SafT";

    /// <summary>predefinedBasicID "Other", used for every category without a mapping.</summary>
    public const string OtherArticleGroup = "04999";

    /// <summary>Menu category to predefinedBasicID of basicType 04 (article groups). Case-insensitive.</summary>
    public Dictionary<string, string> ArticleGroupCodes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string ArticleGroupCodeFor(string category) =>
        ArticleGroupCodes.GetValueOrDefault(category, OtherArticleGroup);

    /// <summary>The published list holds 04001-04021 and 04999.</summary>
    public static bool IsArticleGroupCode(string? code) =>
        code is { Length: 5 }
        && code.All(char.IsAsciiDigit)
        && (code == OtherArticleGroup
            || (string.CompareOrdinal(code, "04001") >= 0 && string.CompareOrdinal(code, "04021") <= 0));
}
