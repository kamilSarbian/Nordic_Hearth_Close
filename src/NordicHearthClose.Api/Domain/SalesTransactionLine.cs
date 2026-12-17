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

    /// <summary>VAT rate snapshot in basis points (2500 = 25 %).</summary>
    public int VatRateBps { get; set; }

    /// <summary>VAT included in <see cref="LineTotalAmount"/>, in øre.</summary>
    public long VatAmount { get; set; }

    /// <summary><see cref="LineTotalAmount"/> minus <see cref="VatAmount"/>, in øre.</summary>
    public long NetAmount { get; set; }
}
