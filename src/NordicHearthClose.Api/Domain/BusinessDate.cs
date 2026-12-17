namespace NordicHearthClose.Api.Domain;

/// <summary>Maps an instant to the restaurant's business date in Europe/Oslo.</summary>
public static class BusinessDate
{
    public static readonly TimeZoneInfo Oslo = TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo");

    public static DateOnly For(DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Oslo).DateTime);
}
