using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Networks;
using NordicHearthClose.Tests.Infrastructure;
using static NordicHearthClose.Tests.Infrastructure.WebhookRequests;

namespace NordicHearthClose.Tests;

/// <summary>
/// The production image, built from the repository's Dockerfile and started the way Render starts
/// it: Production settings, a PORT variable and the nhc_runtime database role.
/// </summary>
[Trait("Category", "Container")]
public sealed class ContainerTests(ContainerTests.Image image, CashRegisterSchema schema)
    : IClassFixture<ContainerTests.Image>, IClassFixture<CashRegisterSchema>, IAsyncLifetime
{
    private const ushort RenderDefaultPort = 10000;

    // The same shape as Render's generateValue: base64 of 256 random bits.
    private readonly string _secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private readonly INetwork _network = new NetworkBuilder().Build();
    private NeonLikeDatabase _database = null!;

    public async Task InitializeAsync()
    {
        await _network.CreateAsync();
        _database = await NeonLikeDatabase.StartAsync(_network);
        await _database.CreateRolesAsync();
    }

    public async Task DisposeAsync()
    {
        await _database.DisposeAsync();
        await _network.DisposeAsync();
    }

    [Fact]
    public async Task Refuses_to_start_until_migrations_and_grants_are_applied()
    {
        await AssertRefusesToStart("Startup refused: the database is missing");

        await _database.MigrateAsync();
        await AssertRefusesToStart("Startup refused: the applied migrations could not be read");

        await _database.GrantRuntimeAsync();
        await using var api = await StartAsync(RenderDefaultPort);
        using var client = Client(api, RenderDefaultPort);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.PostAsync("/api/business-days/2026-12-10/close", content: null)).StatusCode);
        Assert.NotEqual("0", (await api.ExecAsync(["id", "-u"])).Stdout.Trim());
    }

    [Fact]
    public async Task Records_closes_and_exports_a_sale_made_after_midnight_in_oslo()
    {
        const ushort port = 8123;
        await _database.MigrateAsync();
        await _database.GrantRuntimeAsync();
        await using var api = await StartAsync(port, new Dictionary<string, string>
        {
            ["PORT"] = port.ToString(CultureInfo.InvariantCulture),
            ["Api__PublicCloseEndpointEnabled"] = "true",
            // The sale is from an earlier day; a catch-up run could close it before the test does.
            ["Closing__AutoCloseEnabled"] = "false",
        });
        using var client = Client(api, port);

        // 23:30 UTC is 00:30 or 01:30 in Oslo, so the sale belongs to the next day.
        var utcDay = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-3);
        var osloDay = Iso(utcDay.AddDays(1));
        var recorded = await client.SendAsync(Signed(ValidPayload(succeededAt: $"{Iso(utcDay)}T23:30:00Z"), _secret));
        var listed = await (await client.GetAsync($"/api/transactions?businessDate={osloDay}")).ReadJsonAsync();
        var closed = await client.PostAsync($"/api/business-days/{osloDay}/close", content: null);
        var export = await client.GetAsync($"/api/saf-t/cash-register?from={osloDay}&to={osloDay}");

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, recorded.StatusCode);
        Assert.Equal(1, listed.GetProperty("count").GetInt32());
        Assert.Equal(osloDay, listed.GetProperty("transactions")[0].GetProperty("business_date").GetString());
        Assert.Equal(HttpStatusCode.Created, closed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        Assert.Empty(schema.Validate(await export.Content.ReadAsByteArrayAsync()));

        var (stdout, stderr) = await api.GetLogsAsync();
        Assert.DoesNotContain(_secret, stdout + stderr, StringComparison.Ordinal);
    }

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static HttpClient Client(IContainer api, ushort port) =>
        new() { BaseAddress = new Uri($"http://{api.Hostname}:{api.GetMappedPublicPort(port)}") };

    private ContainerBuilder Api() =>
        new ContainerBuilder(image.Tag)
            .WithNetwork(_network)
            .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Production")
            .WithEnvironment("ConnectionStrings__Default", _database.RuntimeConnectionStringInNetwork)
            .WithEnvironment("WEBHOOK_SECRET", _secret);

    private async Task<IContainer> StartAsync(ushort port, IReadOnlyDictionary<string, string>? settings = null)
    {
        var api = Api()
            .WithEnvironment(settings ?? new Dictionary<string, string>())
            .WithPortBinding(port, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer()
                .UntilHttpRequestIsSucceeded(request => request.ForPort(port).ForPath("/health/live")))
            .Build();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        await api.StartAsync(timeout.Token);
        return api;
    }

    private async Task AssertRefusesToStart(string expectedLog)
    {
        await using var api = Api().Build();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        await api.StartAsync(timeout.Token);

        // Waits until the process has ended.
        Assert.NotEqual(0, await api.GetExitCodeAsync(timeout.Token));
        var (stdout, stderr) = await api.GetLogsAsync();
        Assert.Contains(expectedLog, stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("Now listening on", stdout + stderr, StringComparison.Ordinal);
    }

    /// <summary>Builds the image once with the docker CLI; unchanged layers come from its cache.</summary>
    public sealed class Image : IAsyncLifetime
    {
        public string Tag { get; } = "nordic-hearth-close:test";

        public async Task InitializeAsync()
        {
            using var build = Process.Start(new ProcessStartInfo("docker", ["build", "--tag", Tag, RepositoryFiles.Root])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            })!;
            var output = build.StandardOutput.ReadToEndAsync();
            var errors = build.StandardError.ReadToEndAsync();
            await build.WaitForExitAsync();
            Assert.True(build.ExitCode == 0, $"docker build failed:\n{await output}\n{await errors}");
        }

        public Task DisposeAsync() => Task.CompletedTask;
    }
}
