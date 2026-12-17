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
        // Later day: must not appear.
        await Send(Payload("dine_in", "2026-12-11T12:00:00+01:00", "demo", ("Burgers", 1, 10900)));

        var response = await Close("2026-12-10");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("/api/business-days/2026-12-10/z-report", response.Headers.Location?.OriginalString);
        Assert.StartsWith("""{"report":{"schema_version":1,"business_date":""", await response.Content.ReadAsStringAsync());
        var body = await response.ReadJsonAsync();
        var report = body.GetProperty("report");
        Assert.Equal("2026-12-10", report.GetProperty("business_date").GetString());
        Assert.Equal(1, report.GetProperty("report_number").GetInt32());
        Assert.Equal("NOK", report.GetProperty("currency").GetString());
        Assert.Equal(2, report.GetProperty("transaction_count").GetInt32());
        Assert.Equal(71400L, report.GetProperty("gross_total").GetInt64());
        Assert.Equal(59673L, report.GetProperty("net_total").GetInt64());
        Assert.Equal(11727L, report.GetProperty("vat_total").GetInt64());
        Assert.False(report.TryGetProperty("late_transaction_count", out _));
        AssertLateFromEarlier(report, 0, 0L);
        AssertPending(body, 0, 0L);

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

        await using var db = database.CreateDbContext();
        var numbers = await db.SalesTransactions.OrderBy(t => t.BusinessDate).Select(t => t.ZReportNumber).ToListAsync();
        Assert.Equal([1, 1, null], numbers);
    }

    [Fact]
    public async Task Empty_day_can_be_closed_with_a_zero_report()
    {
        var response = await Close("2026-12-09");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.ReadJsonAsync();
        var report = body.GetProperty("report");
        Assert.Equal(1, report.GetProperty("report_number").GetInt32());
        Assert.Equal(0, report.GetProperty("transaction_count").GetInt32());
        Assert.Equal(0L, report.GetProperty("gross_total").GetInt64());
        Assert.Equal(0L, report.GetProperty("net_total").GetInt64());
        Assert.Equal(0L, report.GetProperty("vat_total").GetInt64());
        foreach (var breakdown in new[] { "vat_rates", "categories", "order_types", "payment_providers" })
        {
            Assert.Equal(0, report.GetProperty(breakdown).GetArrayLength());
        }

        AssertLateFromEarlier(report, 0, 0L);
        AssertPending(body, 0, 0L);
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
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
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
    public async Task Concurrent_closes_of_five_days_keep_numbers_gap_free_and_rising_with_the_date()
    {
        // Closes only move forward, so a day that loses the race to a later day gets
        // 409 day_before_last_close. Whatever the interleaving, the stored reports must be
        // numbered 1..k without gaps or duplicates, in the same order as their dates.
        var days = Enumerable.Range(1, 5).Select(d => $"2026-12-{d:00}").ToList();
        _factory.Logs.Clear();

        var responses = await Task.WhenAll(days.Select(Close));

        Assert.DoesNotContain(_factory.Logs.Entries, l => l.Level >= LogLevel.Error);
        Assert.All(responses, r => Assert.Contains(r.StatusCode, new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }));
        foreach (var conflict in responses.Where(r => r.StatusCode == HttpStatusCode.Conflict))
        {
            Assert.Equal("day_before_last_close", (await conflict.ReadJsonAsync()).GetProperty("error_code").GetString());
        }

        await using var db = database.CreateDbContext();
        var stored = await db.BusinessDayCloses.OrderBy(c => c.ReportNumber).Select(c => new { c.ReportNumber, c.BusinessDate }).ToListAsync();
        Assert.Equal(responses.Count(r => r.StatusCode == HttpStatusCode.Created), stored.Count);
        Assert.Equal(Enumerable.Range(1, stored.Count), stored.Select(c => c.ReportNumber));
        Assert.Equal(stored.Select(c => c.BusinessDate).Order(), stored.Select(c => c.BusinessDate));
        Assert.Contains(stored, c => c.BusinessDate == new DateOnly(2026, 12, 5));
    }

    [Fact]
    public async Task Report_numbers_grow_with_the_business_date()
    {
        foreach (var day in new[] { "2026-12-03", "2026-12-05", "2026-12-09" })
        {
            await Send(Payload("dine_in", $"{day}T12:00:00+01:00", "demo", ("Burgers", 1, 10900)));
            Assert.Equal(HttpStatusCode.Created, (await Close(day)).StatusCode);
        }

        await using var db = database.CreateDbContext();
        var stored = await db.BusinessDayCloses.OrderBy(c => c.BusinessDate).Select(c => c.ReportNumber).ToListAsync();
        Assert.Equal([1, 2, 3], stored);
    }

    [Fact]
    public async Task Closing_a_day_before_the_last_closed_day_returns_409_day_before_last_close()
    {
        Assert.Equal(HttpStatusCode.Created, (await Close("2026-12-11")).StatusCode);

        var response = await Close("2026-12-10");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var error = await response.ReadJsonAsync();
        Assert.Equal("day_before_last_close", error.GetProperty("error_code").GetString());
        Assert.Equal("2026-12-11", error.GetProperty("last_closed_business_date").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/business-days/2026-12-10/z-report")).StatusCode);

        // The last closed day itself still answers 200 with its report.
        Assert.Equal(HttpStatusCode.OK, (await Close("2026-12-11")).StatusCode);
        await using var db = database.CreateDbContext();
        Assert.Equal(1, await db.BusinessDayCloses.CountAsync());
    }

    [Fact]
    public async Task Transaction_for_a_skipped_empty_day_is_late_and_goes_into_the_next_report()
    {
        Assert.Equal(HttpStatusCode.Created, (await Close("2026-12-08")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Close("2026-12-10")).StatusCode); // 12-09 skipped (empty)

        await Send(Payload("takeaway", "2026-12-09T12:00:00+01:00", "demo", ("Drinks", 1, 5900)));

        await using (var db = database.CreateDbContext())
        {
            var late = await db.SalesTransactions.SingleAsync();
            Assert.True(late.ReceivedAfterClose);
            Assert.Null(late.ZReportNumber);
        }

        var next = await Close("2026-12-11");

        Assert.Equal(HttpStatusCode.Created, next.StatusCode);
        var report = (await next.ReadJsonAsync()).GetProperty("report");
        Assert.Equal(3, report.GetProperty("report_number").GetInt32());
        Assert.Equal(1, report.GetProperty("transaction_count").GetInt32());
        Assert.Equal(5900L, report.GetProperty("gross_total").GetInt64());
        AssertLateFromEarlier(report, 1, 5900L, "2026-12-09");
        AssertInvariant(report);

        await using var check = database.CreateDbContext();
        Assert.Equal(3, (await check.SalesTransactions.SingleAsync()).ZReportNumber);
    }

    [Fact]
    public async Task Webhook_after_close_waits_as_pending_late_and_does_not_change_the_snapshot()
    {
        const string day = "2026-12-10T12:00:00+01:00";
        await Send(Payload("dine_in", day, "demo", ("Burgers", 1, 10900)));
        var closed = await (await Close("2026-12-10")).ReadJsonAsync();

        await Send(Payload("takeaway", day, "demo", ("Desserts", 1, 12900)));

        var get = await _client.GetAsync("/api/business-days/2026-12-10/z-report");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        var body = await get.ReadJsonAsync();
        Assert.Equal(closed.GetProperty("report").GetRawText(), body.GetProperty("report").GetRawText());
        AssertPending(body, 1, 12900L);

        var again = await Close("2026-12-10");
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        AssertPending(await again.ReadJsonAsync(), 1, 12900L);

        await using var db = database.CreateDbContext();
        var rows = await db.SalesTransactions.OrderBy(t => t.ReceivedAt).Select(t => new { t.ReceivedAfterClose, t.ZReportNumber }).ToListAsync();
        Assert.Equal([(false, (int?)1), (true, (int?)null)], rows.Select(r => (r.ReceivedAfterClose, r.ZReportNumber)));
    }

    [Fact]
    public async Task Snapshot_is_byte_identical_across_reads_while_pending_late_changes()
    {
        await Send(Payload("dine_in", "2026-12-10T12:00:00+01:00", "demo", ("Burgers", 1, 10900)));
        var created = await (await Close("2026-12-10")).Content.ReadAsStringAsync();

        var firstRead = await (await _client.GetAsync("/api/business-days/2026-12-10/z-report")).Content.ReadAsStringAsync();
        await Send(Payload("takeaway", "2026-12-10T13:00:00+01:00", "demo", ("Desserts", 2, 12900)));
        var secondRead = await (await _client.GetAsync("/api/business-days/2026-12-10/z-report")).Content.ReadAsStringAsync();

        Assert.Equal(created, firstRead);
        var createdReport = RawReport(created);
        Assert.Equal(createdReport, RawReport(firstRead));
        Assert.Equal(createdReport, RawReport(secondRead));
        AssertPending(JsonDocument.Parse(firstRead).RootElement, 0, 0L);
        AssertPending(JsonDocument.Parse(secondRead).RootElement, 1, 25800L);
        Assert.NotEqual(firstRead, secondRead);
    }

    [Fact]
    public async Task Late_transaction_from_previous_day_goes_into_the_next_report()
    {
        // D-1: one on-time transaction, close, then one late transaction.
        await Send(Payload("dine_in", "2026-12-09T12:00:00+01:00", "demo", ("Burgers", 1, 10900)));
        Assert.Equal(HttpStatusCode.Created, (await Close("2026-12-09")).StatusCode);
        await Send(Payload("takeaway", "2026-12-09T20:00:00+01:00", "demo", ("Desserts", 1, 12900)));
        AssertPending(await (await _client.GetAsync("/api/business-days/2026-12-09/z-report")).ReadJsonAsync(), 1, 12900L);

        // D: one on-time transaction, close.
        await Send(Payload("dine_in", "2026-12-10T12:00:00+01:00", "stripe_test", ("Burgers", 2, 10900)));
        var closeD = await Close("2026-12-10");

        Assert.Equal(HttpStatusCode.Created, closeD.StatusCode);
        var report = (await closeD.ReadJsonAsync()).GetProperty("report");
        Assert.Equal(2, report.GetProperty("report_number").GetInt32());
        Assert.Equal(2, report.GetProperty("transaction_count").GetInt32());
        Assert.Equal(21800L + 12900L, report.GetProperty("gross_total").GetInt64());
        AssertLateFromEarlier(report, 1, 12900L, "2026-12-09");
        Assert.Equal(
            [(1500, 12900L), (2500, 21800L)],
            Rows(report, "vat_rates", r => (r.GetProperty("rate_bps").GetInt32(), r.GetProperty("gross").GetInt64())));
        Assert.Equal(
            [("dine_in", 1, 21800L), ("takeaway", 1, 12900L)],
            Rows(report, "order_types", r => (r.GetProperty("order_type").GetString()!, r.GetProperty("count").GetInt32(), r.GetProperty("gross").GetInt64())));
        AssertInvariant(report);

        // D-1 no longer has anything pending, and its own snapshot is unchanged.
        var previous = await (await _client.GetAsync("/api/business-days/2026-12-09/z-report")).ReadJsonAsync();
        AssertPending(previous, 0, 0L);
        Assert.Equal(1, previous.GetProperty("report").GetProperty("transaction_count").GetInt32());

        // The late transaction carries report D's number, also in GET /api/transactions.
        var listed = await (await _client.GetAsync("/api/transactions?businessDate=2026-12-09")).ReadJsonAsync();
        Assert.Equal(
            [1, 2],
            listed.GetProperty("transactions").EnumerateArray().Select(t => t.GetProperty("z_report_number").GetInt32()).Order());

        // After closing D-1 and D every transaction has a report number, except one that
        // arrives after D was closed.
        await Send(Payload("takeaway", "2026-12-10T22:00:00+01:00", "demo", ("Drinks", 1, 5900)));
        await using var db = database.CreateDbContext();
        var unassigned = await db.SalesTransactions.Where(t => t.ZReportNumber == null).ToListAsync();
        var onlyPending = Assert.Single(unassigned);
        Assert.Equal(new DateOnly(2026, 12, 10), onlyPending.BusinessDate);
        Assert.True(onlyPending.ReceivedAfterClose);
        Assert.Equal(3, await db.SalesTransactions.CountAsync(t => t.ZReportNumber != null));
    }

    [Fact]
    public async Task Closing_a_day_while_an_earlier_day_with_transactions_is_open_returns_409()
    {
        await Send(Payload("dine_in", "2026-12-08T12:00:00+01:00", "demo", ("Burgers", 1, 10900)));
        await Send(Payload("dine_in", "2026-12-09T12:00:00+01:00", "demo", ("Burgers", 1, 10900)));
        await Send(Payload("dine_in", "2026-12-10T12:00:00+01:00", "demo", ("Burgers", 1, 10900)));

        var response = await Close("2026-12-10");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var error = await response.ReadJsonAsync();
        Assert.Equal("previous_day_not_closed", error.GetProperty("error_code").GetString());
        Assert.Equal("2026-12-08", error.GetProperty("business_date").GetString());

        await using var db = database.CreateDbContext();
        Assert.Equal(0, await db.BusinessDayCloses.CountAsync());
        Assert.Equal(0, await db.SalesTransactions.CountAsync(t => t.ZReportNumber != null));
    }

    [Fact]
    public async Task Earlier_day_without_transactions_does_not_block_closing()
    {
        // 2026-12-09 has no transactions and is never closed.
        await Send(Payload("dine_in", "2026-12-08T12:00:00+01:00", "demo", ("Burgers", 1, 10900)));
        Assert.Equal(HttpStatusCode.Created, (await Close("2026-12-08")).StatusCode);
        await Send(Payload("dine_in", "2026-12-10T12:00:00+01:00", "demo", ("Burgers", 1, 10900)));

        var response = await Close("2026-12-10");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(2, (await response.ReadJsonAsync()).GetProperty("report").GetProperty("report_number").GetInt32());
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

    private static string RawReport(string body) => JsonDocument.Parse(body).RootElement.GetProperty("report").GetRawText();

    private static void AssertPending(JsonElement body, int count, long gross)
    {
        var pending = body.GetProperty("pending_late");
        Assert.Equal(count, pending.GetProperty("count").GetInt32());
        Assert.Equal(gross, pending.GetProperty("gross").GetInt64());
    }

    private static void AssertLateFromEarlier(JsonElement report, int count, long gross, params string[] dates)
    {
        var late = report.GetProperty("late_from_earlier_dates");
        Assert.Equal(count, late.GetProperty("count").GetInt32());
        Assert.Equal(gross, late.GetProperty("gross").GetInt64());
        Assert.Equal(dates, late.GetProperty("business_dates").EnumerateArray().Select(d => d.GetString()!).ToArray());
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
