using System.Net;
using Microsoft.EntityFrameworkCore;
using NordicHearthClose.Tests.Infrastructure;
using static NordicHearthClose.Tests.Infrastructure.WebhookRequests;

namespace NordicHearthClose.Tests;

[Collection(PostgresCollection.Name)]
public sealed class VatIngestionTests(PostgresFixture database) : IAsyncLifetime
{
    private const string Day = "2026-12-10T12:00:00+01:00";

    private ApiFactory _factory = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        await database.ResetAsync();
        // Configured exception list: "Alcohol" always uses the standard rate.
        _factory = new ApiFactory(
            database.ConnectionString,
            ApiFactory.ValidSecret,
            new Dictionary<string, string?> { ["Vat:StandardRateCategories:0"] = "Alcohol" });
        _client = _factory.CreateClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task Dine_in_lines_get_25_percent()
    {
        await Send(Payload("dine_in", Day, lines: [("Burgers", 2, 10900), ("Desserts", 1, 12900)]));

        var lines = await StoredLines();
        Assert.Equal((2500, 4360L, 17440L), Snapshot(lines[0]));
        Assert.Equal((2500, 2580L, 10320L), Snapshot(lines[1]));
    }

    [Fact]
    public async Task Takeaway_lines_get_15_percent()
    {
        await Send(Payload("takeaway", Day, lines: [("Burgers", 1, 10900), ("Desserts", 2, 12900)]));

        var lines = await StoredLines();
        Assert.Equal((1500, 1422L, 9478L), Snapshot(lines[0]));
        Assert.Equal((1500, 3365L, 22435L), Snapshot(lines[1]));
    }

    [Theory]
    [InlineData("takeaway")]
    [InlineData("dine_in")]
    public async Task Category_on_the_exception_list_always_gets_25_percent(string orderType)
    {
        // Case-insensitive match against the configured "Alcohol".
        await Send(Payload(orderType, Day, lines: [("alcohol", 2, 8900), ("Burgers", 1, 10900)]));

        var lines = await StoredLines();
        Assert.Equal((2500, 3560L, 14240L), Snapshot(lines[0]));
        Assert.Equal(orderType == "dine_in" ? 2500 : 1500, lines[1].VatRateBps);
    }

    [Fact]
    public async Task Vat_plus_net_equals_gross_on_every_stored_line()
    {
        await Send(Payload("dine_in", Day, lines: [("Burgers", 3, 10901), ("Desserts", 7, 12903)]));
        await Send(Payload("takeaway", Day, lines: [("Drinks", 9, 4999), ("Burgers", 1, 1)]));

        var lines = await StoredLines();
        Assert.Equal(4, lines.Count);
        Assert.All(lines, l => Assert.Equal(l.LineTotalAmount, l.VatAmount + l.NetAmount));
    }

    [Fact]
    public async Task Transactions_endpoint_exposes_vat_snapshot()
    {
        await Send(Payload("takeaway", Day, lines: [("Burgers", 1, 10900)]));

        var json = await (await _client.GetAsync("/api/transactions?businessDate=2026-12-10")).ReadJsonAsync();
        var transaction = json.GetProperty("transactions")[0];
        var line = transaction.GetProperty("lines")[0];
        Assert.False(transaction.GetProperty("received_after_close").GetBoolean());
        Assert.Equal(1500, line.GetProperty("vat_rate_bps").GetInt32());
        Assert.Equal(1422L, line.GetProperty("vat_amount").GetInt64());
        Assert.Equal(9478L, line.GetProperty("net_amount").GetInt64());
    }

    private static (int, long, long) Snapshot(NordicHearthClose.Api.Domain.SalesTransactionLine line) =>
        (line.VatRateBps, line.VatAmount, line.NetAmount);

    private async Task Send(Dictionary<string, object?> payload)
    {
        var response = await _client.SendAsync(Signed(payload));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private async Task<List<NordicHearthClose.Api.Domain.SalesTransactionLine>> StoredLines()
    {
        await using var db = database.CreateDbContext();
        return await db.SalesTransactionLines.OrderBy(l => l.Position).ThenBy(l => l.Id).ToListAsync();
    }
}
