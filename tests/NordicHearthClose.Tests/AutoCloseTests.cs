using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NordicHearthClose.Api.Closing;
using NordicHearthClose.Api.Domain;
using NordicHearthClose.Tests.Infrastructure;
using static NordicHearthClose.Tests.Infrastructure.WebhookRequests;

namespace NordicHearthClose.Tests;

/// <summary>
/// The automatic close service under a fake clock. Each test starts its own host; the clock only
/// moves when the test advances it, so every run is deterministic.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class AutoCloseTests(PostgresFixture database) : IAsyncLifetime
{
    // 2026-12-10 13:00 in Oslo (CET).
    private static readonly DateTimeOffset Start = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly List<ApiFactory> _factories = [];

    public Task InitializeAsync() => database.ResetAsync();

    public async Task DisposeAsync()
    {
        foreach (var factory in _factories)
        {
            await factory.DisposeAsync();
        }
    }

    [Fact]
    public async Task Advancing_the_clock_to_0300_closes_yesterday_automatically()
    {
        var clock = new FakeTimeProvider(Start);
        var (factory, client) = Host(clock, autoClose: true);
        var state = factory.Services.GetRequiredService<AutoCloseState>();
        await Send(client, clock, Payload("dine_in", "2026-12-10T12:00:00+01:00", "demo", ("Burgers", 2, 10900)));

        // Catch-up at start found nothing (yesterday, 12-09, is empty) and now waits for 03:00.
        await WaitForIdle(state, runs: 1);
        Assert.Equal(new DateTimeOffset(2026, 12, 11, 2, 0, 0, TimeSpan.Zero), state.WaitingUntil);
        Assert.Equal([], state.LastRun!.BusinessDates);

        clock.Advance(new DateTimeOffset(2026, 12, 11, 1, 59, 59, TimeSpan.Zero) - clock.GetUtcNow());
        await Task.Delay(200);
        Assert.Equal(1, state.CompletedRuns);
        Assert.Empty(await Closes());

        clock.Advance(TimeSpan.FromSeconds(1));
        await WaitForIdle(state, runs: 2);

        var close = Assert.Single(await Closes());
        Assert.Equal((new DateOnly(2026, 12, 10), 1, ClosedBy.Auto, 21800L), (close.BusinessDate, close.ReportNumber, close.ClosedBy, close.GrossTotal));
        Assert.DoesNotContain("closed_by", close.ReportJson);
        Assert.Equal(new DateTimeOffset(2026, 12, 11, 2, 0, 0, TimeSpan.Zero), state.LastRun!.At);
        Assert.Equal([new DateOnly(2026, 12, 10)], state.LastRun.BusinessDates);
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 2, 0, 0, TimeSpan.Zero), state.WaitingUntil);
        await using var db = database.CreateDbContext();
        Assert.Equal([1], await db.SalesTransactions.Select(t => t.ZReportNumber).ToListAsync());

        var status = await (await client.GetAsync("/api/business-days/status")).ReadJsonAsync();
        Assert.Equal("2026-12-10", status.GetProperty("last_closed_business_date").GetString());
        Assert.Equal("2026-12-11T02:00:00+00:00", status.GetProperty("last_auto_close").GetProperty("at").GetString());
        Assert.Equal(["2026-12-10"], status.GetProperty("last_auto_close").GetProperty("business_dates").EnumerateArray().Select(d => d.GetString()));
        Assert.Equal("2026-12-12T02:00:00+00:00", status.GetProperty("next_auto_close_at").GetString());
        AssertUnreported(status, 0, 0L, null);
        AssertNoErrors(factory);
    }

    [Fact]
    public async Task Catch_up_at_start_closes_every_overdue_day_in_order_and_skips_empty_days()
    {
        // The host slept from 12-10 to 12-14: webhooks for 12-10, 12-11 and 12-13 arrived while
        // nothing closed (auto close off), 12-12 had no sales, 12-14 is today.
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero));
        var (asleep, asleepClient) = Host(clock, autoClose: false);
        await Send(asleepClient, clock, Payload("dine_in", "2026-12-10T12:00:00+01:00", "demo", ("Burgers", 1, 10900)));
        await Send(asleepClient, clock, Payload("takeaway", "2026-12-11T12:00:00+01:00", "demo", ("Burgers", 2, 10900)));
        await Send(asleepClient, clock, Payload("dine_in", "2026-12-13T23:30:00+01:00", "demo", ("Burgers", 3, 10900)));
        await Send(asleepClient, clock, Payload("dine_in", "2026-12-14T12:00:00+01:00", "demo", ("Burgers", 4, 10900)));
        await asleep.DisposeAsync();
        _factories.Remove(asleep);

        var (factory, client) = Host(clock, autoClose: true);
        var state = factory.Services.GetRequiredService<AutoCloseState>();
        await WaitForIdle(state, runs: 1);

        var closes = await Closes();
        Assert.Equal(
            [
                (new DateOnly(2026, 12, 10), 1, ClosedBy.Auto, 10900L),
                (new DateOnly(2026, 12, 11), 2, ClosedBy.Auto, 21800L),
                (new DateOnly(2026, 12, 13), 3, ClosedBy.Auto, 32700L),
            ],
            closes.Select(c => (c.BusinessDate, c.ReportNumber, c.ClosedBy, c.GrossTotal)));
        Assert.True(closes[0].ClosedAt <= closes[1].ClosedAt && closes[1].ClosedAt <= closes[2].ClosedAt);
        Assert.Equal([new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 11), new DateOnly(2026, 12, 13)], state.LastRun!.BusinessDates);

        await using var db = database.CreateDbContext();
        var today = await db.SalesTransactions.SingleAsync(t => t.BusinessDate == new DateOnly(2026, 12, 14));
        Assert.Null(today.ZReportNumber);

        var status = await (await client.GetAsync("/api/business-days/status")).ReadJsonAsync();
        Assert.Equal("2026-12-13", status.GetProperty("last_closed_business_date").GetString());
        Assert.Equal(["2026-12-10", "2026-12-11", "2026-12-13"], status.GetProperty("last_auto_close").GetProperty("business_dates").EnumerateArray().Select(d => d.GetString()));
        AssertUnreported(status, 1, 43600L, "2026-12-14");
        AssertNoErrors(factory);
    }

    [Fact]
    public async Task Today_is_never_closed_even_with_transactions()
    {
        // 23:59:59 in Oslo on 12-10; the transaction belongs to today.
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 22, 59, 59, TimeSpan.Zero));
        var (asleep, asleepClient) = Host(clock, autoClose: false);
        await Send(asleepClient, clock, Payload("dine_in", "2026-12-10T23:59:00+01:00", "demo", ("Burgers", 1, 10900)));
        await asleep.DisposeAsync();
        _factories.Remove(asleep);

        var (factory, _) = Host(clock, autoClose: true);
        var state = factory.Services.GetRequiredService<AutoCloseState>();
        await WaitForIdle(state, runs: 1);

        Assert.Empty(await Closes());
        Assert.Equal([], state.LastRun!.BusinessDates);
        Assert.Equal(new DateTimeOffset(2026, 12, 11, 2, 0, 0, TimeSpan.Zero), state.WaitingUntil);
        AssertNoErrors(factory);
    }

    [Fact]
    public async Task Nothing_closes_when_auto_close_is_disabled()
    {
        var clock = new FakeTimeProvider(Start);
        var (factory, client) = Host(clock, autoClose: false);
        await Send(client, clock, Payload("dine_in", "2026-12-09T12:00:00+01:00", "demo", ("Burgers", 1, 10900)));

        clock.Advance(TimeSpan.FromDays(3));
        await Task.Delay(200);

        Assert.Empty(await Closes());
        var state = factory.Services.GetRequiredService<AutoCloseState>();
        Assert.Equal(0, state.CompletedRuns);
        Assert.Null(state.WaitingUntil);
        Assert.Contains(factory.Logs.Entries, e => e.Message == "Automatic close is disabled");

        var status = await (await client.GetAsync("/api/business-days/status")).ReadJsonAsync();
        Assert.Equal(JsonValueKind.Null, status.GetProperty("last_closed_business_date").ValueKind);
        Assert.Equal(JsonValueKind.Null, status.GetProperty("last_auto_close").ValueKind);
        Assert.Equal(JsonValueKind.Null, status.GetProperty("next_auto_close_at").ValueKind);
        AssertUnreported(status, 1, 10900L, "2026-12-09");
    }

    [Fact]
    public async Task A_failed_run_is_logged_and_the_next_run_closes_the_day()
    {
        var clock = new FakeTimeProvider(Start);
        var (asleep, asleepClient) = Host(clock, autoClose: false);
        await Send(asleepClient, clock, Payload("dine_in", "2026-12-09T12:00:00+01:00", "demo", ("Burgers", 1, 10900)));
        await asleep.DisposeAsync();
        _factories.Remove(asleep);

        var failures = new FailureBudget(1);
        var (factory, client) = Host(clock, autoClose: true, services => services.AddScoped<IBusinessDayCloser>(provider =>
            new ThrowingCloser(ActivatorUtilities.CreateInstance<BusinessDayCloser>(provider), failures)));
        var state = factory.Services.GetRequiredService<AutoCloseState>();

        await WaitForIdle(state, runs: 1);
        var error = Assert.Single(factory.Logs.Entries, e => e.Level == LogLevel.Error);
        Assert.Equal(typeof(AutoCloseService).FullName, error.Category);
        Assert.Equal("Automatic close failed for business date 2026-12-09", error.Message);
        Assert.Contains("Injected failure", error.Exception);
        Assert.Empty(await Closes());
        Assert.Equal([], state.LastRun!.BusinessDates);

        // The host is still serving requests and the service is waiting for the next run.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/business-days/status")).StatusCode);
        Assert.Equal(new DateTimeOffset(2026, 12, 11, 2, 0, 0, TimeSpan.Zero), state.WaitingUntil);

        clock.Advance(state.WaitingUntil!.Value - clock.GetUtcNow());
        await WaitForIdle(state, runs: 2);

        var close = Assert.Single(await Closes());
        Assert.Equal((new DateOnly(2026, 12, 9), 1, ClosedBy.Auto), (close.BusinessDate, close.ReportNumber, close.ClosedBy));
        Assert.Equal([new DateOnly(2026, 12, 9)], state.LastRun!.BusinessDates);
        Assert.Single(factory.Logs.Entries, e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task Manual_close_just_before_the_run_leaves_nothing_for_auto_and_logs_no_error()
    {
        var clock = new FakeTimeProvider(Start);
        var (factory, client) = Host(clock, autoClose: true);
        var state = factory.Services.GetRequiredService<AutoCloseState>();
        await Send(client, clock, Payload("dine_in", "2026-12-10T12:00:00+01:00", "demo", ("Burgers", 1, 10900)));
        await WaitForIdle(state, runs: 1);

        clock.Advance(new DateTimeOffset(2026, 12, 11, 1, 59, 0, TimeSpan.Zero) - clock.GetUtcNow());
        var manual = await client.PostAsync("/api/business-days/2026-12-10/close", content: null);
        Assert.Equal(HttpStatusCode.Created, manual.StatusCode);

        clock.Advance(TimeSpan.FromMinutes(1));
        await WaitForIdle(state, runs: 2);

        var close = Assert.Single(await Closes());
        Assert.Equal((new DateOnly(2026, 12, 10), 1, ClosedBy.Manual), (close.BusinessDate, close.ReportNumber, close.ClosedBy));
        Assert.Equal([], state.LastRun!.BusinessDates);
        AssertNoErrors(factory);
    }

    [Fact]
    public async Task Status_counts_unreported_transactions_from_days_auto_close_skips()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero));
        var (manual, manualClient) = Host(clock, autoClose: false);
        await Send(manualClient, clock, Payload("dine_in", "2026-12-11T12:00:00+01:00", "demo", ("Burgers", 1, 10900)));
        Assert.Equal(HttpStatusCode.Created, (await manualClient.PostAsync("/api/business-days/2026-12-11/close", content: null)).StatusCode);
        // Late: 12-10 is before the last closed day, so auto close never targets it; it waits for the next report.
        await Send(manualClient, clock, Payload("takeaway", "2026-12-10T12:00:00+01:00", "demo", ("Burgers", 2, 10900)));
        await Send(manualClient, clock, Payload("dine_in", "2026-12-12T12:00:00+01:00", "demo", ("Burgers", 3, 10900)));
        await manual.DisposeAsync();
        _factories.Remove(manual);

        var (factory, client) = Host(clock, autoClose: true);
        var state = factory.Services.GetRequiredService<AutoCloseState>();
        await WaitForIdle(state, runs: 1);

        Assert.Equal([], state.LastRun!.BusinessDates);
        Assert.Single(await Closes());
        var status = await (await client.GetAsync("/api/business-days/status")).ReadJsonAsync();
        Assert.Equal("2026-12-11", status.GetProperty("last_closed_business_date").GetString());
        Assert.Equal("2026-12-12T12:00:00+00:00", status.GetProperty("last_auto_close").GetProperty("at").GetString());
        Assert.Empty(status.GetProperty("last_auto_close").GetProperty("business_dates").EnumerateArray());
        Assert.Equal("2026-12-13T02:00:00+00:00", status.GetProperty("next_auto_close_at").GetString());
        AssertUnreported(status, 2, 54500L, "2026-12-10");
        AssertNoErrors(factory);
    }

    private (ApiFactory Factory, HttpClient Client) Host(
        FakeTimeProvider clock,
        bool autoClose,
        Action<IServiceCollection>? configureServices = null)
    {
        var factory = new ApiFactory(
            database.ConnectionString,
            ApiFactory.ValidSecret,
            new Dictionary<string, string?> { ["Closing:AutoCloseEnabled"] = autoClose ? "true" : "false" },
            clock,
            configureServices);
        _factories.Add(factory);
        return (factory, factory.CreateClient());
    }

    private static async Task Send(HttpClient client, FakeTimeProvider clock, Dictionary<string, object?> payload)
    {
        var response = await client.SendAsync(Signed(payload, timestamp: clock.GetUtcNow().ToUnixTimeSeconds()));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    /// <summary>Waits (in real time) until the service finished <paramref name="runs"/> runs and armed its next timer.</summary>
    private static async Task WaitForIdle(AutoCloseState state, int runs)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (state.CompletedRuns < runs || state.WaitingUntil is null)
        {
            Assert.True(DateTime.UtcNow < deadline, $"Auto close did not finish run {runs}; completed {state.CompletedRuns}.");
            await Task.Delay(20);
        }

        Assert.Equal(runs, state.CompletedRuns);
    }

    private async Task<List<BusinessDayClose>> Closes()
    {
        await using var db = database.CreateDbContext();
        return await db.BusinessDayCloses.OrderBy(c => c.ReportNumber).ToListAsync();
    }

    private static void AssertUnreported(JsonElement status, int count, long gross, string? earliest)
    {
        var unreported = status.GetProperty("unreported");
        Assert.Equal(count, unreported.GetProperty("count").GetInt32());
        Assert.Equal(gross, unreported.GetProperty("gross").GetInt64());
        Assert.Equal(earliest, unreported.GetProperty("earliest_business_date").ValueKind == JsonValueKind.Null ? null : unreported.GetProperty("earliest_business_date").GetString());
    }

    private static void AssertNoErrors(ApiFactory factory) =>
        Assert.DoesNotContain(factory.Logs.Entries, e => e.Level >= LogLevel.Error);

    private sealed class FailureBudget(int failures)
    {
        private int _remaining = failures;

        public bool TryConsume() => Interlocked.Decrement(ref _remaining) >= 0;
    }

    /// <summary>Real closer that throws on its first <see cref="FailureBudget"/> close calls.</summary>
    private sealed class ThrowingCloser(IBusinessDayCloser inner, FailureBudget failures) : IBusinessDayCloser
    {
        public DateOnly TodayInOslo() => inner.TodayInOslo();

        public Task<CloseResult> CloseAsync(DateOnly businessDate, string closedBy, CancellationToken cancellationToken) =>
            failures.TryConsume()
                ? throw new InvalidOperationException("Injected failure")
                : inner.CloseAsync(businessDate, closedBy, cancellationToken);

        public Task<string?> GetAsync(DateOnly businessDate, CancellationToken cancellationToken) =>
            inner.GetAsync(businessDate, cancellationToken);
    }
}
