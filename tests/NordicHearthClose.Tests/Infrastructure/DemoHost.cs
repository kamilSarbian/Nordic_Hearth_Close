using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using NordicHearthClose.Api.Demo;
using NordicHearthClose.Api.SafT;

namespace NordicHearthClose.Tests.Infrastructure;

/// <summary>The API with the demo on, under a fake clock and with a fake download of the XSD.</summary>
public sealed class DemoHost : IAsyncDisposable
{
    // 2026-12-10 13:00 in Oslo (CET).
    public static readonly DateTimeOffset Start = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private DemoHost(ApiFactory factory)
    {
        Factory = factory;
        Client = factory.CreateClient();
    }

    public ApiFactory Factory { get; }

    public HttpClient Client { get; }

    public DemoResetService ResetService => Factory.Services.GetRequiredService<DemoResetService>();

    /// <param name="connectionString">The database.</param>
    /// <param name="clock">The only source of time.</param>
    /// <param name="background">False leaves every background service out, like a process that slept through its timers.</param>
    /// <param name="xsd">What the download returns; by default it fails.</param>
    /// <param name="xsdSha256">The accepted hash; by default that of <paramref name="xsd"/>.</param>
    /// <param name="settings">Extra configuration.</param>
    public static async Task<DemoHost> StartAsync(
        string connectionString,
        FakeTimeProvider clock,
        bool background = true,
        Func<string?>? xsd = null,
        string? xsdSha256 = null,
        IReadOnlyDictionary<string, string?>? settings = null)
    {
        var allSettings = new Dictionary<string, string?>(settings ?? new Dictionary<string, string?>()) { ["Demo:Enabled"] = "true" };
        var factory = new ApiFactory(connectionString, ApiFactory.ValidSecret, allSettings, clock, services =>
        {
            services.AddSingleton(new XsdSource("https://xsd.invalid/schema.xsd", xsdSha256 ?? Sha256(xsd?.Invoke() ?? string.Empty)));
            services.AddHttpClient(CashRegisterXsd.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new FakeDownload(xsd ?? (() => null)));
            if (!background)
            {
                services.RemoveAll<IHostedService>();
            }
        });
        var host = new DemoHost(factory);
        if (background)
        {
            await host.WaitForReset(clock);
        }

        return host;
    }

    /// <summary>Waits (in real time) until the service has handled everything due and armed its next timer.</summary>
    public Task WaitForReset(FakeTimeProvider clock) =>
        Eventually(() => ResetService.WaitingUntil > clock.GetUtcNow(), "the demo reset service to wait for its next run");

    public static async Task Eventually(Func<bool> condition, string description)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {description}.");
            await Task.Delay(20);
        }
    }

    public Task<JsonElement> Post(string action) => Read(Client.PostAsync($"/api/demo/{action}", content: null), HttpStatusCode.OK);

    public Task<JsonElement> PostRefused(string action) =>
        Read(Client.PostAsync($"/api/demo/{action}", content: null), HttpStatusCode.Conflict);

    public Task<JsonElement> Get(string resource) => Read(Client.GetAsync($"/api/demo/{resource}"), HttpStatusCode.OK);

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await Factory.DisposeAsync();
    }

    private static async Task<JsonElement> Read(Task<HttpResponseMessage> request, HttpStatusCode expected)
    {
        using var response = await request;
        Assert.Equal(expected, response.StatusCode);
        return await response.ReadJsonAsync();
    }

    private static string Sha256(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private sealed class FakeDownload(Func<string?> content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(content() is { } xsd
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(xsd) }
                : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }
}
