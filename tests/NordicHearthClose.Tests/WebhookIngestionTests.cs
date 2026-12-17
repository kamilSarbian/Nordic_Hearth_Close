using System.Net;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NordicHearthClose.Tests.Infrastructure;
using static NordicHearthClose.Tests.Infrastructure.WebhookRequests;

namespace NordicHearthClose.Tests;

[Collection(PostgresCollection.Name)]
public sealed class WebhookIngestionTests(PostgresFixture database) : IAsyncLifetime
{
    private ApiFactory _factory = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        await database.ResetAsync();
        _factory = new ApiFactory(database.ConnectionString, ApiFactory.ValidSecret);
        _client = _factory.CreateClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task Valid_webhook_returns_201_and_stores_one_transaction_with_lines()
    {
        var eventId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var body = Serialize(ValidPayload(eventId, paymentId));

        var response = await _client.SendAsync(Signed(body));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = await response.ReadJsonAsync();
        Assert.Equal("recorded", json.GetProperty("status").GetString());
        var transactionId = json.GetProperty("transaction_id").GetGuid();

        await using var db = database.CreateDbContext();
        var stored = await db.SalesTransactions.Include(t => t.Lines).SingleAsync();
        Assert.Equal(transactionId, stored.Id);
        Assert.Equal(eventId, stored.EventId);
        Assert.Equal(paymentId, stored.PaymentId);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(body)), stored.PayloadSha256);
        Assert.Equal("ROA-ABCDEFGHJK23", stored.PublicOrderNumber);
        Assert.Equal("dine_in", stored.OrderType);
        Assert.Equal("NOK", stored.Currency);
        Assert.Equal(34700L, stored.TotalAmount);
        Assert.Equal("demo", stored.PaymentProvider);
        Assert.Equal(new DateTimeOffset(2026, 12, 17, 11, 0, 0, TimeSpan.Zero), stored.SucceededAt);
        Assert.Equal(new DateOnly(2026, 12, 17), stored.BusinessDate);
        Assert.Matches("^[0-9a-f]{64}$", stored.PayloadSha256);

        var lines = stored.Lines.OrderBy(l => l.Position).ToList();
        Assert.Equal(2, lines.Count);
        Assert.Equal(("Burgers", "Fjord Burger", 2, 10900L, 21800L), (lines[0].Category, lines[0].Name, lines[0].Quantity, lines[0].UnitPriceAmount, lines[0].LineTotalAmount));
        Assert.Equal(("Desserts", "Cloudberry Cream", 1, 12900L, 12900L), (lines[1].Category, lines[1].Name, lines[1].Quantity, lines[1].UnitPriceAmount, lines[1].LineTotalAmount));
    }

    [Fact]
    public async Task Same_event_twice_returns_201_then_200_duplicate_ignored_and_keeps_one_row()
    {
        var body = Serialize(ValidPayload());

        var first = await _client.SendAsync(Signed(body));
        var second = await _client.SendAsync(Signed(body));

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal("duplicate_ignored", (await second.ReadJsonAsync()).GetProperty("status").GetString());

        await using var db = database.CreateDbContext();
        Assert.Equal(1, await db.SalesTransactions.CountAsync());
        Assert.Equal(2, await db.SalesTransactionLines.CountAsync());
    }

    [Fact]
    public async Task Twenty_concurrent_deliveries_of_one_event_store_exactly_one_row_without_5xx()
    {
        var body = Serialize(ValidPayload());
        var requests = Enumerable.Range(0, 20).Select(_ => Signed(body)).ToList();

        _factory.Logs.Clear();

        var responses = await Task.WhenAll(requests.Select(request => _client.SendAsync(request)));

        Assert.DoesNotContain(_factory.Logs.Entries, l => l.Level >= LogLevel.Error);
        Assert.DoesNotContain(responses, r => (int)r.StatusCode >= 500);
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(19, responses.Count(r => r.StatusCode == HttpStatusCode.OK));

        await using var db = database.CreateDbContext();
        Assert.Equal(1, await db.SalesTransactions.CountAsync());
        Assert.Equal(2, await db.SalesTransactionLines.CountAsync());
    }

    [Fact]
    public async Task Same_event_id_with_different_amount_returns_409_event_payload_mismatch_and_stores_nothing()
    {
        var eventId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var original = ValidPayload(eventId, paymentId);
        var changed = ValidPayload(eventId, paymentId);
        changed.Lines()[0]["unit_price_amount"] = 11900L;
        changed.Lines()[0]["line_total_amount"] = 23800L;
        changed.Order()["total_amount"] = 36700L;
        changed.Payment()["amount"] = 36700L;

        var first = await _client.SendAsync(Signed(original));
        _factory.Logs.Clear();
        var second = await _client.SendAsync(Signed(changed));

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("event_payload_mismatch", (await second.ReadJsonAsync()).GetProperty("error_code").GetString());
        Assert.DoesNotContain(_factory.Logs.Entries, l => l.Level >= LogLevel.Error);

        await using var db = database.CreateDbContext();
        var stored = await db.SalesTransactions.Include(t => t.Lines).SingleAsync();
        Assert.Equal(34700L, stored.TotalAmount);
        Assert.Equal(21800L, stored.Lines.Single(l => l.Position == 1).LineTotalAmount);
        Assert.Equal(2, await db.SalesTransactionLines.CountAsync());
    }

    [Fact]
    public async Task New_event_for_an_already_recorded_payment_returns_409_and_stores_nothing()
    {
        var paymentId = Guid.NewGuid();
        var first = await _client.SendAsync(Signed(ValidPayload(paymentId: paymentId)));
        var second = await _client.SendAsync(Signed(ValidPayload(paymentId: paymentId)));

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("payment_already_recorded", (await second.ReadJsonAsync()).GetProperty("error_code").GetString());

        await using var db = database.CreateDbContext();
        Assert.Equal(1, await db.SalesTransactions.CountAsync());
        Assert.Equal(2, await db.SalesTransactionLines.CountAsync());
    }

    [Fact]
    public async Task Business_date_uses_europe_oslo_so_late_utc_evening_is_next_day()
    {
        var response = await _client.SendAsync(Signed(ValidPayload(succeededAt: "2026-12-17T23:30:00Z")));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        await using (var db = database.CreateDbContext())
        {
            var stored = await db.SalesTransactions.SingleAsync();
            Assert.Equal(new DateOnly(2026, 12, 18), stored.BusinessDate);
        }

        var nextDay = await (await _client.GetAsync("/api/transactions?businessDate=2026-12-18")).ReadJsonAsync();
        Assert.Equal("2026-12-18", nextDay.GetProperty("business_date").GetString());
        Assert.Equal(1, nextDay.GetProperty("count").GetInt32());
        var transaction = nextDay.GetProperty("transactions")[0];
        Assert.Equal(34700L, transaction.GetProperty("total_amount").GetInt64());
        Assert.Equal(2, transaction.GetProperty("lines").GetArrayLength());

        var utcDay = await (await _client.GetAsync("/api/transactions?businessDate=2026-12-17")).ReadJsonAsync();
        Assert.Equal(0, utcDay.GetProperty("count").GetInt32());
    }

    [Theory]
    [InlineData("")]
    [InlineData("2026-13-01")]
    [InlineData("18.12.2026")]
    public async Task Transactions_with_invalid_business_date_returns_400(string businessDate)
    {
        var response = await _client.GetAsync($"/api/transactions?businessDate={businessDate}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("invalid_business_date", (await response.ReadJsonAsync()).GetProperty("error_code").GetString());
    }

    [Fact]
    public async Task Health_returns_200_when_database_is_reachable()
    {
        var response = await _client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
