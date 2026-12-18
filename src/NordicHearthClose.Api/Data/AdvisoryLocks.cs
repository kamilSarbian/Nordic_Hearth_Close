namespace NordicHearthClose.Api.Data;

/// <summary>Transaction-scoped PostgreSQL advisory lock keys (pg_advisory_xact_lock(int, int)).</summary>
public static class AdvisoryLocks
{
    /// <summary>
    /// One global closing lock (objid 0). Webhook inserts take it shared, so they never block each
    /// other; a day close takes it exclusively. Every transaction therefore commits either before a
    /// close (and is included or blocks it via previous_day_not_closed) or after it (and is late).
    /// The exclusive hold also makes Z report numbering (MAX + 1) gap-free and unique.
    /// </summary>
    public const int ClosingClass = 7_001;

    public const int ClosingObject = 0;

    /// <summary>
    /// Serializes the transaction count of demo inserts. Always taken after the shared closing
    /// lock and never by a close or a reset, so the two locks cannot deadlock.
    /// </summary>
    public const int DemoCapacityClass = 7_002;

    public const int DemoCapacityObject = 0;
}
