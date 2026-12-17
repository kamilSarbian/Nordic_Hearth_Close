using System.Text.Json;
using System.Text.Json.Serialization;

namespace NordicHearthClose.Api.Webhooks;

// Every member is nullable so that missing fields become 422 validation errors
// instead of silent defaults. Amounts are long: a fractional JSON number fails
// deserialization, so no float or decimal ever reaches the domain.

public sealed class PaymentWebhookPayload
{
    public string? EventId { get; set; }

    public string? EventType { get; set; }

    public string? OccurredAt { get; set; }

    public WebhookOrder? Order { get; set; }

    public WebhookPayment? Payment { get; set; }
}

public sealed class WebhookOrder
{
    public string? PublicOrderNumber { get; set; }

    public string? OrderType { get; set; }

    public string? Currency { get; set; }

    public long? TotalAmount { get; set; }

    public List<WebhookOrderLine?>? Lines { get; set; }
}

public sealed class WebhookOrderLine
{
    public int? Position { get; set; }

    public string? Category { get; set; }

    public string? Name { get; set; }

    public int? Quantity { get; set; }

    public long? UnitPriceAmount { get; set; }

    public long? LineTotalAmount { get; set; }
}

public sealed class WebhookPayment
{
    public string? PaymentId { get; set; }

    public string? Provider { get; set; }

    public long? Amount { get; set; }

    public string? SucceededAt { get; set; }
}

public static class WebhookJson
{
    /// <summary>snake_case, numbers only as JSON numbers (no "21800" strings).</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        NumberHandling = JsonNumberHandling.Strict,
    };
}
