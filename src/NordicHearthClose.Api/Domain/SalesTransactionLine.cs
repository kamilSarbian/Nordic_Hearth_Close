namespace NordicHearthClose.Api.Domain;

/// <summary>One immutable order line snapshot of a <see cref="SalesTransaction"/>.</summary>
public sealed class SalesTransactionLine
{
    public Guid Id { get; set; }

    public Guid SalesTransactionId { get; set; }

    public int Position { get; set; }

    public required string Category { get; set; }

    public required string Name { get; set; }

    public int Quantity { get; set; }

    /// <summary>Unit price in minor units (øre).</summary>
    public long UnitPriceAmount { get; set; }

    /// <summary>Unit price times quantity, in minor units (øre).</summary>
    public long LineTotalAmount { get; set; }
}
