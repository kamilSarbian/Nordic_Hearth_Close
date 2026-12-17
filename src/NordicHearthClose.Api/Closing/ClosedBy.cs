namespace NordicHearthClose.Api.Closing;

/// <summary>Who closed a business day. Stored in business_day_closes.closed_by, outside the snapshot.</summary>
public static class ClosedBy
{
    public const string Manual = "manual";
    public const string Auto = "auto";
}
