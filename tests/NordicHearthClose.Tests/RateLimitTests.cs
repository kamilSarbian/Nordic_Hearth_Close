using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Time.Testing;
using NordicHearthClose.Api.RateLimiting;
using NordicHearthClose.Tests.Infrastructure;

namespace NordicHearthClose.Tests;

[Collection(PostgresCollection.Name)]
public sealed class RateLimitTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string BadSignature = "/api/demo/send-bad-signature";

    private static readonly Dictionary<string, string?> SmallLimits = new()
    {
        ["RateLimits:Demo:PerClient"] = "3",
        ["RateLimits:Demo:Global"] = "5",
        ["RateLimits:Close:PerClient"] = "1",
        ["RateLimits:Export:PerClient"] = "1",
        ["RateLimits:Read:PerClient"] = "1",
    };

    public Task InitializeAsync() => postgres.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task One_client_is_limited_across_the_group_while_others_continue()
    {
        await using var demo = await StartAsync();
        Assert.Equal(HttpStatusCode.OK, (await Send(demo, HttpMethod.Post, "/api/demo/send-order", "198.51.100.1")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(demo, HttpMethod.Post, "/api/demo/resend", "198.51.100.1")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(demo, HttpMethod.Post, BadSignature, "198.51.100.1")).StatusCode);

        var refused = await Send(demo, HttpMethod.Post, BadSignature, "198.51.100.1");
        var other = await Send(demo, HttpMethod.Post, BadSignature, "198.51.100.2");

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal("rate_limit_exceeded", (await refused.ReadJsonAsync()).GetProperty("error_code").GetString());
        Assert.InRange(refused.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 60);
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
    }

    [Fact]
    public async Task A_forged_x_forwarded_for_does_not_get_around_the_global_limit()
    {
        await using var demo = await StartAsync();

        var statuses = new List<HttpStatusCode>();
        for (var i = 1; i <= 8; i++)
        {
            statuses.Add((await Send(demo, HttpMethod.Post, BadSignature, $"203.0.113.{i}, 198.51.100.7")).StatusCode);
        }

        Assert.Equal(Enumerable.Repeat(HttpStatusCode.OK, 5).Concat(Enumerable.Repeat(HttpStatusCode.TooManyRequests, 3)), statuses);
    }

    [Fact]
    public async Task Requests_refused_per_client_do_not_use_up_the_global_limit()
    {
        await using var demo = await StartAsync();
        for (var i = 0; i < 20; i++)
        {
            await Send(demo, HttpMethod.Post, BadSignature, "198.51.100.1");
        }

        Assert.Equal(HttpStatusCode.OK, (await Send(demo, HttpMethod.Post, BadSignature, "198.51.100.2")).StatusCode);
    }

    [Theory]
    [InlineData("POST", "/api/demo/close-today")]
    [InlineData("GET", "/api/demo/export")]
    [InlineData("GET", "/api/saf-t/cash-register")]
    [InlineData("GET", "/api/demo/status")]
    [InlineData("GET", "/api/transactions")]
    [InlineData("GET", "/api/business-days/status")]
    [InlineData("GET", "/api/business-days/2026-12-09/z-report")]
    [InlineData("GET", "/health")]
    public async Task Every_endpoint_that_uses_the_database_is_limited(string method, string path)
    {
        await using var demo = await StartAsync();

        var first = await Send(demo, new HttpMethod(method), path, "198.51.100.1");
        var second = await Send(demo, new HttpMethod(method), path, "198.51.100.1");

        Assert.NotEqual(HttpStatusCode.TooManyRequests, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
    }

    [Fact]
    public async Task Liveness_is_not_limited_and_a_browser_can_read_a_refusal()
    {
        await using var demo = await StartAsync(("Api:CorsOrigins:0", "https://www.kamilsarbian.dev"));
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await Send(demo, HttpMethod.Get, "/health/live", "198.51.100.1")).StatusCode);
        }

        await Send(demo, HttpMethod.Get, "/api/demo/status", "198.51.100.1");
        var refused = await Send(demo, HttpMethod.Get, "/api/demo/status", "198.51.100.1");

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal(["https://www.kamilsarbian.dev"], refused.Headers.GetValues("Access-Control-Allow-Origin"));
    }

    [Theory]
    [InlineData("Demo", 10, 60)]
    [InlineData("Close", 3, 10)]
    [InlineData("Export", 5, 20)]
    [InlineData("Read", 60, 300)]
    public void Shipped_limits(string group, int perClient, int global)
    {
        using var settings = JsonDocument.Parse(RepositoryFiles.Read("src/NordicHearthClose.Api/appsettings.json"));
        var limit = settings.RootElement.GetProperty("RateLimits").GetProperty(group);

        Assert.Equal((perClient, global), (limit.GetProperty("PerClient").GetInt32(), limit.GetProperty("Global").GetInt32()));
    }

    [Theory]
    [InlineData("198.51.100.1", "198.51.100.1")]
    [InlineData(" 198.51.100.1 , 10.0.0.1", "198.51.100.1")]
    [InlineData("::ffff:198.51.100.1", "198.51.100.1")]
    [InlineData("2001:db8:1:2:aaaa::1", "20010db800010002")]
    [InlineData("2001:db8:1:2:bbbb::2", "20010db800010002")]
    [InlineData("not-an-address", "192.0.2.10")]
    [InlineData("", "192.0.2.10")]
    [InlineData(null, "192.0.2.10")]
    public void Client_key_is_the_first_forwarded_address_or_the_connection(string? header, string expected)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.10");
        if (header is not null)
        {
            context.Request.Headers[ClientAddress.Header] = header;
        }

        Assert.Equal(expected, ClientAddress.KeyFor(context));
    }

    private async Task<DemoHost> StartAsync(params (string Key, string Value)[] settings)
    {
        var all = new Dictionary<string, string?>(SmallLimits);
        foreach (var (key, value) in settings)
        {
            all[key] = value;
        }

        return await DemoHost.StartAsync(postgres.ConnectionString, new FakeTimeProvider(DemoHost.Start), settings: all);
    }

    private static Task<HttpResponseMessage> Send(DemoHost demo, HttpMethod method, string path, string forwardedFor)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add(ClientAddress.Header, forwardedFor);
        request.Headers.Add("Origin", "https://www.kamilsarbian.dev");
        return demo.Client.SendAsync(request);
    }
}
