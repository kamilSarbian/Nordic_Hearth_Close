using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using NordicHearthClose.Tests.Infrastructure;
using static NordicHearthClose.Tests.Infrastructure.WebhookRequests;

namespace NordicHearthClose.Tests;

/// <summary>Health endpoints, the close switch and CORS, with the real appsettings of each environment.</summary>
[Collection(PostgresCollection.Name)]
public sealed class ProductionSurfaceTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string Portfolio = "https://www.kamilsarbian.dev";
    private const string AllowOrigin = "Access-Control-Allow-Origin";

    public Task InitializeAsync() => postgres.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Liveness_does_not_need_the_database_but_health_does()
    {
        await using var factory = new ApiFactory("Host=127.0.0.1;Port=1;Database=unused;Username=unused", ApiFactory.ValidSecret);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health")).StatusCode);
    }

    [Fact]
    public async Task Production_has_no_public_close_endpoint()
    {
        await using var factory = Create("Production");
        using var client = factory.CreateClient();

        var close = await client.PostAsync("/api/business-days/2026-12-10/close", content: null);
        var openApi = await client.GetStringAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.NotFound, close.StatusCode);
        Assert.DoesNotContain("/close", openApi, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
    }

    [Fact]
    public void Production_settings_turn_the_automatic_close_and_the_demo_on_and_sql_logging_off()
    {
        // Read from the file, because ApiFactory overrides the first two.
        using var settings = JsonDocument.Parse(RepositoryFiles.Read("src/NordicHearthClose.Api/appsettings.Production.json"));

        Assert.True(settings.RootElement.GetProperty("Closing").GetProperty("AutoCloseEnabled").GetBoolean());
        Assert.True(settings.RootElement.GetProperty("Demo").GetProperty("Enabled").GetBoolean());
        Assert.Equal(
            "Warning",
            settings.RootElement.GetProperty("Logging").GetProperty("LogLevel")
                .GetProperty("Microsoft.EntityFrameworkCore.Database.Command").GetString());
    }

    [Fact]
    public async Task Demo_endpoints_do_not_exist_when_the_demo_is_off()
    {
        await using var factory = Create("Production");
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/demo/status")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/demo/send-order", content: null)).StatusCode);
    }

    [Fact]
    public async Task Automatic_close_works_while_the_public_close_is_disabled()
    {
        // Recorded on 10 December; the second host starts a day later and catches up.
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
        await using (var first = Create("Production", clock))
        {
            using var sender = first.CreateClient();
            var request = Signed(ValidPayload(succeededAt: "2026-12-10T12:00:00+01:00"), timestamp: clock.GetUtcNow().ToUnixTimeSeconds());
            Assert.Equal(HttpStatusCode.Created, (await sender.SendAsync(request)).StatusCode);
        }

        clock.Advance(TimeSpan.FromDays(1));
        await using var second = Create("Production", clock, autoClose: true);
        using var client = second.CreateClient();

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while ((await client.GetAsync("/api/business-days/2026-12-10/z-report", timeout.Token)).StatusCode != HttpStatusCode.OK)
        {
            await Task.Delay(50, timeout.Token);
        }

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.PostAsync("/api/business-days/2026-12-10/close", content: null)).StatusCode);
    }

    [Theory]
    [InlineData("Production", Portfolio, true)]
    [InlineData("Production", "https://kamilsarbian.dev", false)]
    [InlineData("Production", "http://localhost:5173", false)]
    [InlineData("Production", "https://www.kamilsarbian.dev.example.com", false)]
    [InlineData("Development", Portfolio, true)]
    [InlineData("Development", "http://localhost:5173", true)]
    [InlineData("Development", "http://localhost:5174", true)]
    [InlineData("Development", "http://localhost:5175", false)]
    public async Task Cors_allows_only_the_configured_origins(string environment, string origin, bool allowed)
    {
        await using var factory = Create(environment);
        using var client = factory.CreateClient();
        using var get = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        get.Headers.Add("Origin", origin);

        var response = await client.SendAsync(get);
        var preflight = await Preflight(client, origin, "POST");

        string[] expected = allowed ? [origin] : [];
        Assert.Equal(expected, Header(response, AllowOrigin));
        Assert.Equal(expected, Header(preflight, AllowOrigin));
        Assert.Empty(Header(response, "Access-Control-Allow-Credentials"));
    }

    [Fact]
    public async Task Cors_preflight_offers_only_get_and_post()
    {
        await using var factory = Create("Production");
        using var client = factory.CreateClient();

        var preflight = await Preflight(client, Portfolio, "DELETE");

        Assert.Equal(["GET,POST"], Header(preflight, "Access-Control-Allow-Methods"));
    }

    private ApiFactory Create(string environment, TimeProvider? clock = null, bool autoClose = false) =>
        new(
            postgres.ConnectionString,
            ApiFactory.ValidSecret,
            new Dictionary<string, string?> { ["Closing:AutoCloseEnabled"] = autoClose ? "true" : "false" },
            clock,
            environment: environment);

    private static async Task<HttpResponseMessage> Preflight(HttpClient client, string origin, string method)
    {
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/business-days/status");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", method);
        request.Headers.Add("Access-Control-Request-Headers", "content-type");
        return await client.SendAsync(request);
    }

    private static string[] Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? [.. values] : [];
}
