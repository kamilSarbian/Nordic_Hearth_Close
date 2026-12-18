using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NordicHearthClose.Api.Demo;
using NordicHearthClose.Api.Domain;
using NordicHearthClose.Api.Webhooks;
using NordicHearthClose.Tests.Infrastructure;
using Npgsql;

namespace NordicHearthClose.Tests;

[Collection(PostgresCollection.Name)]
public sealed class DemoTests(PostgresFixture postgres, CashRegisterSchema schema)
    : IClassFixture<CashRegisterSchema>, IAsyncLifetime
{
    private readonly FakeTimeProvider _clock = new(DemoHost.Start);

    public Task InitializeAsync() => postgres.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Send_order_records_a_menu_order_paid_today()
    {
        await using var demo = await StartAsync();

        var answer = await demo.Post("send-order");

        Assert.Equal(201, answer.GetProperty("webhook_status").GetInt32());
        Assert.Equal("recorded", answer.GetProperty("webhook_body").GetProperty("status").GetString());
        var sale = Assert.Single(await SalesSinceReset());
        Assert.Equal(answer.GetProperty("webhook_body").GetProperty("transaction_id").GetGuid(), sale.Id);
        Assert.Equal(new DateOnly(2026, 12, 10), sale.BusinessDate);
        Assert.Equal("demo", sale.PaymentProvider);
        Assert.All(sale.Lines, line => Assert.Contains(new DemoMenuItem(line.Category, line.Name, line.UnitPriceAmount), DemoOrders.Menu));
    }

    [Fact]
    public void Random_orders_always_satisfy_the_webhook_contract()
    {
        for (var i = 0; i < 500; i++)
        {
            var payload = JsonSerializer.Deserialize<PaymentWebhookPayload>(DemoOrders.CreateRandom(DemoHost.Start), WebhookJson.Options)!;

            Assert.Null(PaymentWebhookValidator.Validate(payload).Error);
        }
    }

    [Fact]
    public async Task Resend_is_ignored_as_a_duplicate()
    {
        await using var demo = await StartAsync();
        await demo.Post("send-order");
        _clock.Advance(TimeSpan.FromMinutes(6)); // The first signature is too old by now.

        var answer = await demo.Post("resend");

        Assert.Equal(200, answer.GetProperty("webhook_status").GetInt32());
        Assert.Equal("duplicate_ignored", answer.GetProperty("webhook_body").GetProperty("status").GetString());
        Assert.Single(await SalesSinceReset());
    }

    [Fact]
    public async Task Resend_needs_an_order_from_this_process_and_this_instance()
    {
        await using (var first = await StartAsync())
        {
            await first.Post("send-order");
        }

        await using var restarted = await StartAsync();
        Assert.Equal("send_order_first", (await restarted.PostRefused("resend")).GetProperty("error_code").GetString());

        await restarted.Post("send-order");
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal("send_order_first", (await restarted.PostRefused("resend")).GetProperty("error_code").GetString());
        Assert.Empty(await SalesSinceReset());
    }

    [Fact]
    public async Task Bad_signature_is_answered_401_and_stores_nothing()
    {
        await using var demo = await StartAsync();

        var answer = await demo.Post("send-bad-signature");

        Assert.Equal(401, answer.GetProperty("webhook_status").GetInt32());
        Assert.Equal("invalid_signature", answer.GetProperty("webhook_body").GetProperty("error_code").GetString());
        Assert.Empty(await SalesSinceReset());
        Assert.Contains(demo.Factory.Logs.Entries, e => e.Message == "Rejected webhook signature: InvalidSignature");
        Assert.Equal("send_order_first", (await demo.PostRefused("resend")).GetProperty("error_code").GetString());
    }

    [Fact]
    public async Task Close_today_closes_once_and_brings_the_reset_forward_once()
    {
        await using var demo = await StartAsync();
        await demo.Post("send-order");

        var first = await demo.Post("close-today");
        _clock.Advance(TimeSpan.FromMinutes(5));
        var second = await demo.Post("close-today");

        Assert.Equal((201, 200), (first.GetProperty("close_status").GetInt32(), second.GetProperty("close_status").GetInt32()));
        var report = first.GetProperty("close_body").GetProperty("report");
        Assert.Equal("2026-12-10", report.GetProperty("business_date").GetString());
        Assert.Equal((4, 1), (report.GetProperty("report_number").GetInt32(), report.GetProperty("transaction_count").GetInt32()));
        Assert.Equal(report.GetRawText(), second.GetProperty("close_body").GetProperty("report").GetRawText());
        Assert.Equal("2026-12-10T12:15:00+00:00", first.GetProperty("next_reset_at").GetString());
        Assert.Equal("2026-12-10T12:15:00+00:00", second.GetProperty("next_reset_at").GetString());
    }

    [Fact]
    public async Task Close_today_after_midnight_also_closes_yesterday()
    {
        await using var demo = await StartAsync();
        await demo.Post("send-order");
        _clock.Advance(new DateTimeOffset(2026, 12, 10, 23, 30, 0, TimeSpan.Zero) - _clock.GetUtcNow()); // 00:30 on the 11th.

        var answer = await demo.Post("close-today");

        Assert.Equal(201, answer.GetProperty("close_status").GetInt32());
        Assert.Equal("2026-12-11", answer.GetProperty("close_body").GetProperty("report").GetProperty("business_date").GetString());
        Assert.Equal([(4, new DateOnly(2026, 12, 10)), (5, new DateOnly(2026, 12, 11))], (await Reports()).Skip(3));
    }

    [Fact]
    public async Task Export_works_right_after_a_reset_and_is_valid_against_the_official_xsd()
    {
        await using var demo = await StartAsync();

        var fresh = await demo.Get("export");
        await demo.Post("send-order");
        await demo.Post("close-today");
        var closed = await demo.Get("export");

        Assert.StartsWith("SAF-T Cash Register_999999999_", fresh.GetProperty("file_name").GetString(), StringComparison.Ordinal);
        Assert.Empty(schema.Validate(Encoding.UTF8.GetBytes(fresh.GetProperty("xml").GetString()!)));
        Assert.Empty(schema.Validate(Encoding.UTF8.GetBytes(closed.GetProperty("xml").GetString()!)));
        Assert.DoesNotContain(">2026-12-10</transDate>", Plain(fresh), StringComparison.Ordinal);
        Assert.Contains(">2026-12-07</transDate>", Plain(fresh), StringComparison.Ordinal);
        Assert.Contains(">2026-12-09</transDate>", Plain(fresh), StringComparison.Ordinal);
        Assert.Contains(">2026-12-10</transDate>", Plain(closed), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Export_in_early_january_stays_within_the_calendar_year()
    {
        _clock.Advance(new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero) - _clock.GetUtcNow());
        await using var demo = await StartAsync();

        var xml = Plain(await demo.Get("export"));

        Assert.Contains(">2027-01-01</transDate>", xml, StringComparison.Ordinal);
        Assert.DoesNotContain(">2026-12-31</transDate>", xml, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Status_describes_the_instance()
    {
        await using var demo = await StartAsync();
        await demo.Post("send-order");

        var status = await demo.Get("status");

        Assert.Equal("2026-12-10T12:00:00+00:00", status.GetProperty("last_reset_at").GetString());
        Assert.Equal("2026-12-11T03:00:00+00:00", status.GetProperty("next_reset_at").GetString());
        Assert.Equal((1, 100), (status.GetProperty("transactions_since_reset").GetInt32(), status.GetProperty("transaction_limit").GetInt32()));
        Assert.Equal([1, 2, 3], status.GetProperty("z_reports").EnumerateArray().Select(r => r.GetProperty("report_number").GetInt32()));
        Assert.Equal("unavailable", status.GetProperty("xsd_validation").GetString());
        Assert.Equal(DemoEndpoints.Note, status.GetProperty("note").GetString());
    }

    [Fact]
    public async Task Concurrent_orders_stop_exactly_at_the_limit_and_duplicates_still_work()
    {
        await using var demo = await StartAsync();
        var statuses = new System.Collections.Concurrent.ConcurrentBag<string>();
        await Parallel.ForEachAsync(Enumerable.Range(0, 110), new ParallelOptions { MaxDegreeOfParallelism = 10 }, async (_, token) =>
        {
            using var response = await demo.Client.PostAsync("/api/demo/send-order", content: null, token);
            var body = await response.ReadJsonAsync();
            statuses.Add((int)response.StatusCode + " " + (body.TryGetProperty("error_code", out var code) ? code.GetString() : "recorded"));
        });

        Assert.Equal(100, statuses.Count(s => s == "200 recorded"));
        Assert.Equal(10, statuses.Count(s => s == "409 demo_capacity_reached"));
        Assert.Equal(100, (await SalesSinceReset()).Count);
        Assert.Equal("duplicate_ignored", (await demo.Post("resend")).GetProperty("webhook_body").GetProperty("status").GetString());

        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(201, (await demo.Post("send-order")).GetProperty("webhook_status").GetInt32());
    }

    [Fact]
    public async Task Running_service_resets_at_0400_in_oslo()
    {
        await using var demo = await StartAsync();
        await demo.Post("send-order");

        _clock.Advance(new DateTimeOffset(2026, 12, 11, 2, 59, 59, TimeSpan.Zero) - _clock.GetUtcNow());
        await Task.Delay(200);
        Assert.Single(await SalesSinceReset());

        _clock.Advance(TimeSpan.FromSeconds(1));
        await demo.WaitForReset(_clock);

        await AssertFreshInstance(new DateTimeOffset(2026, 12, 11, 3, 0, 0, TimeSpan.Zero), firstDay: new DateOnly(2026, 12, 8));
        Assert.DoesNotContain(demo.Factory.Logs.Entries, e => e.Level >= LogLevel.Error);
    }

    [Fact]
    public async Task Running_service_resets_15_minutes_after_a_demo_close()
    {
        await using var demo = await StartAsync();
        await demo.Post("send-order");
        await demo.Post("close-today");
        var due = DemoHost.Start.AddMinutes(15);
        await DemoHost.Eventually(() => demo.ResetService.WaitingUntil == due, "the earlier reset to be scheduled");

        _clock.Advance(TimeSpan.FromMinutes(15));
        await demo.WaitForReset(_clock);

        await AssertFreshInstance(due, firstDay: new DateOnly(2026, 12, 7));
    }

    [Fact]
    public async Task Start_after_a_sleep_catches_up_with_a_missed_reset()
    {
        await using (var asleep = await StartAsync())
        {
            await asleep.Post("send-order");
        }

        _clock.Advance(TimeSpan.FromDays(3));
        await using var awake = await StartAsync();

        await AssertFreshInstance(DemoHost.Start.AddDays(3), firstDay: new DateOnly(2026, 12, 10));
    }

    [Fact]
    public async Task Demo_requests_do_an_overdue_reset_themselves_and_only_once()
    {
        await using var demo = await StartAsync(background: false);
        await demo.Post("send-order");
        await demo.Post("close-today");
        _clock.Advance(TimeSpan.FromMinutes(15));

        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => demo.Get("status")));

        Assert.All(answers, status => Assert.Equal("2026-12-10T12:15:00+00:00", status.GetProperty("last_reset_at").GetString()));
        await AssertFreshInstance(DemoHost.Start.AddMinutes(15), firstDay: new DateOnly(2026, 12, 7));
        // The first request of the test made the first instance.
        Assert.Equal(2, demo.Factory.Logs.Entries.Count(e => e.Message.StartsWith("Demo instance recreated", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Z_reports_stay_immutable_after_a_reset()
    {
        await using var demo = await StartAsync();

        await using var db = postgres.CreateDbContext();
        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => db.Database.ExecuteSqlRawAsync("UPDATE business_day_closes SET gross_total = 1"));

        Assert.Equal(PostgresErrorCodes.RestrictViolation, exception.SqlState);
    }

    [Theory]
    [InlineData("2026-12-10T12:00:00Z", null, "2026-12-11T03:00:00Z")] // CET
    [InlineData("2026-07-10T12:00:00Z", null, "2026-07-11T02:00:00Z")] // CEST
    [InlineData("2026-12-10T12:00:00Z", "2026-12-10T13:00:00Z", "2026-12-10T13:15:00Z")]
    [InlineData("2026-12-10T12:00:00Z", "2026-12-11T02:50:00Z", "2026-12-11T03:00:00Z")] // 04:00 comes first.
    public void Next_reset(string lastReset, string? firstClose, string expected) =>
        Assert.Equal(
            DateTimeOffset.Parse(expected),
            DemoSchedule.NextReset(DateTimeOffset.Parse(lastReset), firstClose is null ? null : DateTimeOffset.Parse(firstClose)));

    private Task<DemoHost> StartAsync(bool background = true) =>
        DemoHost.StartAsync(postgres.ConnectionString, _clock, background);

    private static string Plain(JsonElement export) => export.GetProperty("xml").GetString()!;

    private async Task AssertFreshInstance(DateTimeOffset resetAt, DateOnly firstDay)
    {
        await using var db = postgres.CreateDbContext();
        Assert.Equal(resetAt, (await db.DemoInstances.SingleAsync()).LastResetAt);
        Assert.Equal([(1, firstDay), (2, firstDay.AddDays(1)), (3, firstDay.AddDays(2))], await Reports());
        Assert.Empty(await SalesSinceReset());
        Assert.False(await db.SalesTransactions.AnyAsync(t => t.ZReportNumber == null));
    }

    private async Task<List<(int Number, DateOnly Date)>> Reports()
    {
        await using var db = postgres.CreateDbContext();
        return [.. (await db.BusinessDayCloses.OrderBy(c => c.ReportNumber).ToListAsync()).Select(c => (c.ReportNumber, c.BusinessDate))];
    }

    private async Task<List<SalesTransaction>> SalesSinceReset()
    {
        await using var db = postgres.CreateDbContext();
        return await db.SalesTransactions
            .Include(t => t.Lines)
            .Where(t => t.ReceivedAt >= db.DemoInstances.Single().LastResetAt)
            .ToListAsync();
    }
}
