using System.Globalization;
using System.Xml;
using NordicHearthClose.Api.Domain;

namespace NordicHearthClose.Api.SafT;

/// <summary>Value formatting for the file. Always invariant, whatever the host's culture.</summary>
public static class SafTFormat
{
    /// <summary>Øre to kroner with exactly two decimals: 27700 becomes "277.00".</summary>
    public static string Amount(long ore) => (ore / 100m).ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>Basis points to percent with exactly two decimals: 2500 becomes "25.00".</summary>
    public static string Percent(int bps) => (bps / 100m).ToString("0.00", CultureInfo.InvariantCulture);

    public static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Wall clock in Europe/Oslo.</summary>
    public static DateTime Oslo(DateTimeOffset instant) => TimeZoneInfo.ConvertTime(instant, BusinessDate.Oslo).DateTime;

    public static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Date(DateTimeOffset instant) => Oslo(instant).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Time(DateTimeOffset instant) => Oslo(instant).ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>Replaces characters XML 1.0 cannot carry (webhook text may contain control characters).</summary>
    public static string Text(string value) =>
        string.Concat(value.EnumerateRunes().Select(r =>
            r.Value > char.MaxValue || XmlConvert.IsXmlChar((char)r.Value) ? r.ToString() : "\uFFFD"));
}
