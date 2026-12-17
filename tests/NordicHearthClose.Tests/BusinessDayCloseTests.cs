using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NordicHearthClose.Api.Domain;
using NordicHearthClose.Tests.Infrastructure;
using Npgsql;
using static NordicHearthClose.Tests.Infrastructure.WebhookRequests;

namespace NordicHearthClose.Tests;

[Collection(PostgresCollection.Name)]
public sealed class BusinessDayCloseTests(PostgresFixture database) : IAsyncLifetime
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
    public async Task Mixed_day_report_has_correct_totals_per_rate_category_order_type_and_provider()
    {
        const string day = "2026-12-10T12:00:00+01:00";
        await Send(Payload("dine_in", day, "demo", ("Burgers", 2, 10900), ("Desserts", 1, 12900)));
        await Send(Payload("takeaway", day, "stripe_test", ("Burgers", 1, 10900), ("Desserts", 2, 12900)));
        // Other day: must not appear.
        await Send(Payload("dine_in", "2026-12-11T12:00:00+01:00", "demo", ("Burgers", 1, 10900)));

        var response = await Close("2026-12-10");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("/api/business-days/2026-12-10/z-report", response.Headers.Location?.OriginalString);
        var report = await response.ReadJsonAsync();
        Assert.Equal("2026-12-10", report.GetProperty("business_date").GetString());
        Assert.Equal(1, report.GetProperty("report_number").GetInt32());
        Assert.Equal("NOK", report.GetProperty("currency").GetString());
        Assert.Equal(2, report.GetProperty("transaction_count").GetInt32());
        Assert.Equal(71400L, report.GetProperty("gross_total").GetInt64());
        Assert.Equal(59673L, report.GetProperty("net_total").GetInt64());
        Assert.Equal(11727L, report.GetProperty("vat_total").GetInt64());
        Assert.Equal(0, report.GetProperty("late_transaction_count").GetInt32());

        Assert.Equal(
            [(1500, 36700L, 31913L, 4787L), (2500, 34700L, 27760L, 6940L)],
            Rows(report, "vat_rates", r => (r.GetProperty("rate_bps").GetInt32(), r.GetProperty("gross").GetInt64(), r.GetProperty("net").GetInt64(), r.GetProperty("vat").GetInt64())));
        Assert.Equal(
            [("Burgers", 3L, 32700L), ("Desserts", 3L, 38700L)],
            Rows(report, "categories", r => (r.GetProperty("category").GetString()!, r.GetProperty("quantity").GetInt64(), r.GetProperty("gross").GetInt64())));
        Assert.Equal(
            [("dine_in", 1, 34700L), ("takeaway", 1, 36700L)],
            Rows(report, "order_types", r => (r.GetProperty("order_type").GetString()!, r.GetProperty("count").GetInt32(), r.GetProperty("gross").GetInt64())));
        Assert.Equal(
            [("demo", 1, 34700L), ("stripe_test", 1, 36700L)],
            Rows(report, "payment_providers", r => (r.GetProperty("payment_provider").GetString()!, r.GetProperty("count").GetInt32(), r.GetProperty("gross").GetInt64())));

        AssertInvariant(report);
    }

    [Fact]
    public async Task Empty_day_can_be_closed_with_a_zero_report()
    {
        var response = await Close("2026-12-09");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var report = await response.ReadJsonAsync();
        Assert.Equal(1, report.GetProperty("report_number").GetInt32());
        Assert.Equal(0, report.GetProperty("transaction_count").GetInt32());
        Assert.Equal(0L, report.GetProperty("gross_total").GetInt64());
        Assert.Equal(0L, report.GetProperty("net_total").GetInt64());
        Assert.Equal(0L, report.GetProperty("vat_total").GetInt64());
        foreach (var breakdown in new[] { "vat_rates", "categories", "order_types", "payment_providers" })
        {
            Assert.Equal(0, report.GetProperty(breakdown).GetArrayLength());
        }

        AssertInvariant(report);
    }

    [Fact]
    public async Task Closing_again_returns_200_with_the_same_report()
    {
        await Send(Payload("dine_in", "2026-12-10T12:00:00+01:00", "demo", ("Burgers", 1, 10900)));

        var first = await Close("2026-12-10");
        var second = await Close("2026-12-10");

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal((await first.Content.ReadAsStringAsync()), (await second.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task Ten_concurrent_closes_of_one_day_produce_one_report_and_one_number()
    {
        await Send(Payload("dine_in", "2026-12-10T12:00:00+01:00", "demo", ("Burgers", 1, 10900)));
        _factory.Logs.Clear();

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Close("2026-12-10")));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(9, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        var bodies = await Task.WhenAll(responses.Select(r => r.Content.ReadAsStringAsync()));
        Assert.Single(bodies.Distinct());
        Assert.DoesNotContain(_factory.Logs.Entries, l => l.Level >= LogLevel.Error);

        await using var db = database.CreateDbContext();
        var close = await db.BusinessDayCloses.SingleAsync();
        Assert.Equal(1, close.ReportNumber);
    }

    [Fact]
    public async Task Concurrent_closes_of_five_days_get_numbers_1_to_5_without_gaps_or_duplicates()
    {
        var days = Enumerable.Range(1, 5).Select(d => $"2026-12-{d:00}").ToList();
        _factory.Logs.Clear();

        var responses = await Task.WhenAll(days.Select(Close));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        var numbers = new List<int>();
        foreach (var response in responses)
        {
            numbers.Add((await response.ReadJsonAsync()).GetProperty("report_number").GetInt32());
        }

        Assert.Equal([1, 2, 3, 4, 5], numbers.Order());
        Assert.DoesNotContain(_factory.Logs.Entries, l => l.Level >= LogLevel.Error);

        await using var db = database.CreateDbContext();
        var stored = await db.BusinessDayCloses.OrderBy(c => c.ReportNumber).Select(c => c.ReportNumber).ToListAsync();
        Assert.Equal([1, 2, 3, 4, 5], stored);
    }

    [Fact]
    public async Task Webhook_after_close_is_stored_as_late_and_does_not_change_the_report()
    {
        const string day = "2026-12-10T12:00:00+01:00";
        await Send(Payload("dine_in", day, "demo", ("Burgers", 1, 10900)));
        var closed = await Close("2026-12-10");
        var closedBody = await closed.Content.ReadAsStringAsync();

        await Send(Payload("takeaway", day, "demo", ("Desserts", 1, 12900)));

        var get = await _client.GetAsync("/api/business-days/2026-12-10/z-report");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        var report = await get.ReadJsonAsync();
        var original = JsonDocument.Parse(closedBody).RootElement;
        Assert.Equal(1, report.GetProperty("late_transaction_count").GetInt32());
        Assert.Equal(original.GetProperty("report_number").GetInt32(), report.GetProperty("report_number").GetInt32());
        Assert.Equal(1, report.GetProperty("transaction_count").GetInt32());
        Assert.Equal(10900L, report.GetProperty("gross_total").GetInt64());
        Assert.Equal(original.GetProperty("closed_at").GetString(), report.GetProperty("closed_at").GetString());
        Assert.Equal(original.GetProperty("vat_rates").GetRawText(), report.GetProperty("vat_rates").GetRawText());

        var again = await Close("2026-12-10");
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(1, (await again.ReadJsonAsync()).GetProperty("late_transaction_count").GetInt32());

        await using var db = database.CreateDbContext();
        var flags = await db.SalesTransactions.OrderBy(t => t.ReceivedAt).Select(t => t.ReceivedAfterClose).ToListAsync();
        Assert.Equal([false, true], flags);
    }

    [Fact]
    public async Task Future_business_date_returns_422()
    {
        var tomorrow = BusinessDate.For(DateTimeOffset.UtcNow).AddDays(1).ToString("yyyy-MM-dd");

        var response = await Close(tomorrow);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("business_date_in_future", (await response.ReadJsonAsync()).GetProperty("error_code").GetString());
        await using var db = database.CreateDbContext();
        Assert.Equal(0, await db.BusinessDayCloses.CountAsync());
    }

    [Fact]
    public async Task Today_can_be_closed()
    {
        var today = BusinessDate.For(DateTimeOffset.UtcNow).ToString("yyyy-MM-dd");

        Assert.Equal(HttpStatusCode.Created, (await Close(today)).StatusCode);
    }

    [Theory]
    [InlineData("2026-13-01")]
    [InlineData("10.12.2026")]
    [InlineData("today")]
    public async Task Malformed_date_returns_400_for_close_and_get(string date)
    {
        var close = await Close(date);
        var get = await _client.GetAsync($"/api/business-days/{date}/z-report");

        Assert.Equal(HttpStatusCode.BadRequest, close.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, get.StatusCode);
        Assert.Equal("invalid_business_date", (await close.ReadJsonAsync()).GetProperty("error_code").GetString());
    }

    [Fact]
    public async Task Z_report_of_a_day_that_is_not_closed_returns_404()
    {
        var response = await _client.GetAsync("/api/business-days/2026-12-10/z-report");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("business_day_not_closed", (await response.ReadJsonAsync()).GetProperty("error_code").GetString());
    }

    [Theory]
    [InlineData("UPDATE business_day_closes SET gross_total = gross_total + 1")]
    [InlineData("DELETE FROM business_day_closes")]
    public async Task Stored_report_rows_cannot_be_updated_or_deleted(string sql)
    {
        Assert.Equal(HttpStatusCode.Created, (await Close("2026-12-10")).StatusCode);

        await using var db = database.CreateDbContext();
        var error = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync(sql));
        Assert.Contains("immutable", error.MessageText);
        Assert.Equal(1, await db.BusinessDayCloses.CountAsync());
    }

    private static void AssertInvariant(JsonElement report)
    {
        var gross = report.GetProperty("gross_total").GetInt64();
        Assert.Equal(gross, Sum(report, "vat_rates", "gross"));
        Assert.Equal(gross, Sum(report, "categories", "gross"));
        Assert.Equal(gross, Sum(report, "order_types", "gross"));
        Assert.Equal(gross, Sum(report, "payment_providers", "gross"));
        Assert.Equal(gross, Sum(report, "vat_rates", "net") + Sum(report, "vat_rates", "vat"));
    }

    private static long Sum(JsonElement report, string array, string field) =>
        report.GetProperty(array).EnumerateArray().Sum(e => e.GetProperty(field).GetInt64());

    private static List<T> Rows<T>(JsonElement report, string array, Func<JsonElement, T> select) =>
        report.GetProperty(array).EnumerateArray().Select(select).ToList();

    private Task<HttpResponseMessage> Close(string date) =>
        _client.PostAsync($"/api/business-days/{date}/close", content: null);

    private async Task Send(Dictionary<string, object?> payload)
    {
        var response = await _client.SendAsync(Signed(payload));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }
}
