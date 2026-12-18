namespace NordicHearthClose.Api.Configuration;

/// <summary>The public demo, bound from the "Demo" configuration section.</summary>
public sealed class DemoOptions
{
    public const string SectionName = "Demo";

    /// <summary>
    /// Whether /api/demo exists and the data is reset on a schedule. Off by default, because a
    /// reset deletes every transaction and Z report in the database.
    /// </summary>
    public bool? Enabled { get; set; }
}
