using System.Net;
using System.Xml.Linq;
using Microsoft.Extensions.Time.Testing;
using NordicHearthClose.Api.SafT;
using static NordicHearthClose.Tests.Infrastructure.WebhookRequests;

namespace NordicHearthClose.Tests.Infrastructure;

/// <summary>The API under a fixed clock, with short helpers for sales, closes and exports.</summary>
public sealed class SafTHost : IAsyncDisposable
{
    private const string OrderNumberAlphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";

    // 2026-12-20 13:30:45 in Oslo (CET).
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 30, 45, TimeSpan.Zero);

    private readonly FakeTimeProvider _clock = new(Now);
    private int _orders;

    public SafTHost(string connectionString)
    {
        Factory = new ApiFactory(connectionString, ApiFactory.ValidSecret, timeProvider: _clock);
        Client = Factory.CreateClient();
    }

    public ApiFactory Factory { get; }

    public HttpClient Client { get; }

    /// <summary>Records one sale through the webhook and returns its public order number.</summary>
    public async Task<string> Sell(
        string succeededAt,
        string orderType = "dine_in",
        string provider = "demo",
        params (string Category, int Quantity, long UnitPrice)[] lines)
    {
        var payload = Payload(orderType, succeededAt, provider, lines.Length > 0 ? lines : [("Burgers", 1, 10000)]);
        var orderNumber = "ROA-AAAAAAAAAAA" + OrderNumberAlphabet[_orders++];
        payload.Order()["public_order_number"] = orderNumber;
        var response = await Client.SendAsync(Signed(payload, timestamp: _clock.GetUtcNow().ToUnixTimeSeconds()));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return orderNumber;
    }

    public async Task Close(string date)
    {
        var response = await Client.PostAsync($"/api/business-days/{date}/close", content: null);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    public Task<HttpResponseMessage> Get(string from, string to) =>
        Client.GetAsync($"/api/saf-t/cash-register?from={from}&to={to}");

    public async Task<byte[]> Export(string from, string to)
    {
        var response = await Get(from, to);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsByteArrayAsync();
    }

    public async Task<XDocument> ExportXml(string from, string to) =>
        XDocument.Load(new MemoryStream(await Export(from, to)));

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await Factory.DisposeAsync();
    }
}

public static class SafTXml
{
    /// <summary>Every descendant with this local name in the SAF-T namespace.</summary>
    public static IReadOnlyList<XElement> All(this XContainer container, string name) =>
        container.Descendants(SafTCashRegisterBuilder.Ns + name).ToList();

    /// <summary>The value of the only descendant with this name.</summary>
    public static string Value(this XContainer container, string name) => Assert.Single(container.All(name)).Value;

    /// <summary>The value of a direct child.</summary>
    public static string? Child(this XElement element, string name) =>
        element.Element(SafTCashRegisterBuilder.Ns + name)?.Value;
}
