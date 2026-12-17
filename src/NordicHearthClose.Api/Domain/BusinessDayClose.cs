namespace NordicHearthClose.Api.Domain;

/// <summary>Immutable snapshot of one closed business day (Z report). A trigger rejects UPDATE and DELETE.</summary>
public sealed class BusinessDayClose
{
    public Guid Id { get; set; }

    public DateOnly BusinessDate { get; set; }

    /// <summary>Gap-free sequence across all closes, starting at 1.</summary>
    public int ReportNumber { get; set; }

    public DateTimeOffset ClosedAt { get; set; }

    /// <summary>"manual" or "auto". Not part of the report snapshot.</summary>
    public required string ClosedBy { get; set; }

    public int TransactionCount { get; set; }

    public long GrossTotal { get; set; }

    /// <summary>
    /// The full Z report as JSON text. Stored as PostgreSQL json (not jsonb), which keeps the
    /// exact bytes, so every read returns the snapshot byte for byte as it was written.
    /// </summary>
    public required string ReportJson { get; set; }
}
