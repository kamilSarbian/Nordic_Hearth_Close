namespace NordicHearthClose.Api.Data;

/// <summary>
/// Transaction-scoped PostgreSQL advisory lock keys (pg_advisory_xact_lock(int, int)).
/// Lock order is always: business day, then report number. Never the reverse.
/// </summary>
public static class AdvisoryLocks
{
    /// <summary>Per business day (objid = DateOnly.DayNumber). Webhook inserts take it shared, close takes it exclusive.</summary>
    public const int BusinessDayClass = 7_001;

    /// <summary>Single global lock (objid 0) that serializes Z report numbering.</summary>
    public const int ReportNumberClass = 7_002;
}
