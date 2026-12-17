using System.Globalization;

namespace NordicHearthClose.Api.Configuration;

/// <summary>Automatic nightly close, bound from the "Closing" configuration section.</summary>
public sealed class ClosingOptions
{
    public const string SectionName = "Closing";

    public bool? AutoCloseEnabled { get; set; }

    /// <summary>Local Europe/Oslo time of day, "HH:mm" (default "03:00").</summary>
    public string AutoCloseLocalTime { get; set; } = "03:00";

    public TimeOnly LocalTime => TimeOnly.ParseExact(AutoCloseLocalTime, "HH:mm", CultureInfo.InvariantCulture);

    public static bool IsValid(ClosingOptions options) =>
        options.AutoCloseEnabled is not null
        && TimeOnly.TryParseExact(options.AutoCloseLocalTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
}
