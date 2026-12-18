using System.Globalization;
using System.Text.Json;
using NordicHearthClose.Api.Webhooks;

namespace NordicHearthClose.Api.Demo;

public sealed record DemoMenuItem(string Category, string Name, long PriceAmount);

/// <summary>Builds webhook bodies from a fixed copy of the Nordic Hearth menu.</summary>
public static class DemoOrders
{
    private const string OrderNumberAlphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

    public static readonly IReadOnlyList<DemoMenuItem> Menu =
    [
        new("Starters", "Roasted Root Vegetable Soup", 10900),
        new("Starters", "Smoked Salmon Toast", 14900),
        new("Starters", "Crispy Cauliflower", 12900),
        new("Main Courses", "Pan-Seared Cod", 28900),
        new("Main Courses", "Nordic Chicken Plate", 25900),
        new("Main Courses", "Mushroom Barley Bowl", 21900),
        new("Burgers", "Classic Beef Burger", 22900),
        new("Burgers", "Fjord Fish Burger", 23900),
        new("Burgers", "Plant Burger", 21900),
        new("Desserts", "Warm Apple Cake", 11900),
        new("Desserts", "Dark Chocolate Mousse", 12900),
        new("Desserts", "Vanilla Panna Cotta", 11900),
        new("Drinks", "Cloudberry Spritz", 7900),
        new("Drinks", "Norwegian Apple Juice", 6900),
        new("Drinks", "Sparkling Water", 4900),
    ];

    /// <summary>One to four different menu items, one to three of each.</summary>
    public static byte[] CreateRandom(DateTimeOffset paidAt)
    {
        var random = Random.Shared;
        var items = random.GetItems([.. Menu], random.Next(1, 5)).Distinct();
        return Create(
            random.Next(2) == 0 ? "dine_in" : "takeaway",
            paidAt,
            [.. items.Select(item => (item, random.Next(1, 4)))]);
    }

    public static byte[] Create(string orderType, DateTimeOffset paidAt, IReadOnlyList<(DemoMenuItem Item, int Quantity)> items)
    {
        var timestamp = paidAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var total = items.Sum(i => i.Item.PriceAmount * i.Quantity);
        var payload = new PaymentWebhookPayload
        {
            EventId = Guid.NewGuid().ToString(),
            EventType = PaymentWebhookValidator.SupportedEventType,
            OccurredAt = timestamp,
            Order = new WebhookOrder
            {
                PublicOrderNumber = "ROA-" + new string(Random.Shared.GetItems<char>(OrderNumberAlphabet, 12)),
                OrderType = orderType,
                Currency = PaymentWebhookValidator.SupportedCurrency,
                TotalAmount = total,
                Lines =
                [
                    .. items.Select((line, position) => new WebhookOrderLine
                    {
                        Position = position,
                        Category = line.Item.Category,
                        Name = line.Item.Name,
                        Quantity = line.Quantity,
                        UnitPriceAmount = line.Item.PriceAmount,
                        LineTotalAmount = line.Item.PriceAmount * line.Quantity,
                    }),
                ],
            },
            Payment = new WebhookPayment
            {
                PaymentId = Guid.NewGuid().ToString(),
                Provider = "demo",
                Amount = total,
                SucceededAt = timestamp,
            },
        };
        return JsonSerializer.SerializeToUtf8Bytes(payload, WebhookJson.Options);
    }
}
