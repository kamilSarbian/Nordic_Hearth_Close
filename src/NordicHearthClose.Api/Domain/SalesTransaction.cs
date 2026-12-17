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

    /// <summary>True when the business day was already closed when this row was stored.</summary>
    public bool ReceivedAfterClose { get; set; }

    public List<SalesTransactionLine> Lines { get; set; } = [];
}
