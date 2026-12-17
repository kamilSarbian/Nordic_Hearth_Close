using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using NordicHearthClose.Api.Webhooks;

namespace NordicHearthClose.Tests.Infrastructure;

/// <summary>Builds contract payloads and signs them the way Nordic Hearth would.</summary>
public static class WebhookRequests
{
    public const string Route = "/webhooks/nordic-hearth/payments";

    public static Dictionary<string, object?> ValidPayload(
        Guid? eventId = null,
        Guid? paymentId = null,
        string succeededAt = "2026-12-17T12:00:00+01:00")
    {
        return new Dictionary<string, object?>
        {
            ["event_id"] = (eventId ?? Guid.NewGuid()).ToString(),
            ["event_type"] = "payment.succeeded",
            ["occurred_at"] = succeededAt,
            ["order"] = new Dictionary<string, object?>
            {
                ["public_order_number"] = "ROA-ABCDEFGHJK23",
                ["order_type"] = "dine_in",
                ["currency"] = "NOK",
                ["total_amount"] = 34700L,
                ["lines"] = new List<Dictionary<string, object?>>
                {
                    Line(1, "Burgers", "Fjord Burger", 2, 10900),
                    Line(2, "Desserts", "Cloudberry Cream", 1, 12900),
                },
            },
            ["payment"] = new Dictionary<string, object?>
            {
                ["payment_id"] = (paymentId ?? Guid.NewGuid()).ToString(),
                ["provider"] = "demo",
                ["amount"] = 34700L,
                ["succeeded_at"] = succeededAt,
            },
        };
    }

    /// <summary>A valid payload with the given order type, provider and lines; totals are derived.</summary>
    public static Dictionary<string, object?> Payload(
        string orderType,
        string succeededAt,
        string provider = "demo",
        params (string Category, int Quantity, long UnitPrice)[] lines)
    {
        var payload = ValidPayload(succeededAt: succeededAt);
        var builtLines = lines
            .Select((line, index) => Line(index + 1, line.Category, $"{line.Category} item {index + 1}", line.Quantity, line.UnitPrice))
            .ToList();
        var total = lines.Sum(l => l.UnitPrice * l.Quantity);
        payload.Order()["order_type"] = orderType;
        payload.Order()["lines"] = builtLines;
        payload.Order()["total_amount"] = total;
        payload.Payment()["amount"] = total;
        payload.Payment()["provider"] = provider;
        return payload;
    }

    public static Dictionary<string, object?> Line(int position, string category, string name, int quantity, long unitPrice) =>
        new()
        {
            ["position"] = position,
            ["category"] = category,
            ["name"] = name,
            ["quantity"] = quantity,
            ["unit_price_amount"] = unitPrice,
            ["line_total_amount"] = unitPrice * quantity,
        };

    public static Dictionary<string, object?> Order(this Dictionary<string, object?> payload) =>
        (Dictionary<string, object?>)payload["order"]!;

    public static Dictionary<string, object?> Payment(this Dictionary<string, object?> payload) =>
        (Dictionary<string, object?>)payload["payment"]!;

    public static List<Dictionary<string, object?>> Lines(this Dictionary<string, object?> payload) =>
        (List<Dictionary<string, object?>>)payload.Order()["lines"]!;

    public static byte[] Serialize(object payload) => JsonSerializer.SerializeToUtf8Bytes(payload);

    public static HttpRequestMessage Signed(
        object payload,
        string secret = ApiFactory.ValidSecret,
        long? timestamp = null)
    {
        return Signed(Serialize(payload), secret, timestamp);
    }

    public static HttpRequestMessage Signed(byte[] body, string secret = ApiFactory.ValidSecret, long? timestamp = null)
    {
        var ts = (timestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ToString(CultureInfo.InvariantCulture);
        var signature = "sha256=" + Convert.ToHexStringLower(WebhookSignatureVerifier.ComputeSignature(secret, ts, body));
        return Unsigned(body, ts, signature);
    }

    public static HttpRequestMessage Unsigned(byte[] body, string? timestamp, string? signature)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Route)
        {
            Content = new ByteArrayContent(body),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        if (timestamp is not null)
        {
            request.Headers.Add(WebhookSignatureVerifier.TimestampHeader, timestamp);
        }

        if (signature is not null)
        {
            request.Headers.Add(WebhookSignatureVerifier.SignatureHeader, signature);
        }

        return request;
    }

    public static async Task<JsonElement> ReadJsonAsync(this HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    public static string Utf8(byte[] bytes) => Encoding.UTF8.GetString(bytes);
}
