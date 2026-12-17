namespace NordicHearthClose.Api.Domain;

/// <summary>One paid Nordic Hearth order, recorded exactly once per webhook event.</summary>
public sealed class SalesTransaction
{
    public Guid Id { get; set; }

    public Guid EventId { get; set; }

    public Guid PaymentId { get; set; }

    /// <summary>Lowercase hex SHA-256 of the raw webhook body that created this row.</summary>
    public required string PayloadSha256 { get; set; }

    public required string PublicOrderNumber { get; set; }

    public required string OrderType { get; set; }

    public required string Currency { get; set; }

    /// <summary>Order total in minor units (øre).</summary>
    public long TotalAmount { get; set; }

    public required string PaymentProvider { get; set; }

    public DateTimeOffset OccurredAt { get; set; }

    public DateTimeOffset SucceededAt { get; set; }

    /// <summary>Calendar date of <see cref="SucceededAt"/> in Europe/Oslo.</summary>
    public DateOnly BusinessDate { get; set; }

    public DateTimeOffset ReceivedAt { get; set; }

    /// <summary>
    /// True when, at insert time, a day on or after this transaction's business date was already
    /// closed (business_date &lt;= last closed date). Such a transaction goes into the next report.
    /// </summary>
    public bool ReceivedAfterClose { get; set; }

    /// <summary>
    /// Number of the Z report that includes this transaction; NULL until a close picks it up.
    /// A late transaction is included by the next close after its own day was closed.
    /// </summary>
    public int? ZReportNumber { get; set; }

    public List<SalesTransactionLine> Lines { get; set; } = [];
}
