using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NordicHearthClose.Api.Configuration;
using NordicHearthClose.Tests.Infrastructure;

namespace NordicHearthClose.Tests;

/// <summary>
/// Startup validation runs before any database access, so no container is needed.
/// The rejection tests start a plain in-process host with the application's own option
/// registration (<see cref="OptionsRegistration.AddCloseOptions"/>) and configuration that
/// exists only in that host: no environment variables, no appsettings, no shared state.
/// They do not go through WebApplicationFactory: when Program's own app.Run() fails fast, the
/// factory can lose the race to its already disposed host and throw ObjectDisposedException
/// instead of the validation error.
/// </summary>
public sealed class StartupConfigurationTests
{
    // Never connected to: the host must refuse to start before touching the database.
    private const string UnusedConnectionString = "Host=127.0.0.1;Port=1;Database=unused;Username=unused";

    private static readonly IReadOnlyDictionary<string, string?> ValidSettings = new Dictionary<string, string?>
    {
        ["WEBHOOK_SECRET"] = ApiFactory.ValidSecret,
        ["ConnectionStrings:Default"] = UnusedConnectionString,
        ["Vat:DineInRateBps"] = "2500",
        ["Vat:TakeawayRateBps"] = "1500",
        ["Vat:StandardRateBps"] = "2500",
        ["Closing:AutoCloseEnabled"] = "false",
        ["Closing:AutoCloseLocalTime"] = "03:00",
        ["Api:PublicCloseEndpointEnabled"] = "true",
        ["Demo:Enabled"] = "false",
        ["RateLimits:Demo:PerClient"] = "10",
        ["RateLimits:Demo:Global"] = "60",
        ["RateLimits:Close:PerClient"] = "3",
        ["RateLimits:Close:Global"] = "10",
        ["RateLimits:Export:PerClient"] = "5",
        ["RateLimits:Export:Global"] = "20",
        ["RateLimits:Read:PerClient"] = "60",
        ["RateLimits:Read:Global"] = "300",
    };

    [Fact]
    public async Task Valid_settings_start()
    {
        using var host = BuildHost(new Dictionary<string, string?>());

        await host.StartAsync();
        await host.StopAsync();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("too-short-secret")]
    [InlineData("0123456789012345678901234567890")] // 31 characters
    public async Task App_does_not_start_without_a_32_character_webhook_secret(string? secret)
    {
        var exception = await StartAndExpectValidationFailure<WebhookOptions>("WEBHOOK_SECRET", secret);

        Assert.Equal(["WEBHOOK_SECRET must be set and at least 32 characters long."], exception.Failures);
    }

    [Theory]
    [InlineData("Vat:DineInRateBps", "10001")]
    [InlineData("Vat:TakeawayRateBps", "-1")]
    [InlineData("Vat:StandardRateBps", "")]
    public async Task App_does_not_start_with_an_invalid_vat_rule(string key, string value)
    {
        var exception = await StartAndExpectValidationFailure<VatOptions>(key, value);

        Assert.Equal([$"{key} must be set to 0-10000."], exception.Failures);
    }

    [Theory]
    [InlineData("Closing:AutoCloseLocalTime", "3:00")]
    [InlineData("Closing:AutoCloseLocalTime", "25:00")]
    [InlineData("Closing:AutoCloseLocalTime", "")]
    [InlineData("Closing:AutoCloseEnabled", "")]
    public async Task App_does_not_start_with_an_invalid_closing_schedule(string key, string value)
    {
        var exception = await StartAndExpectValidationFailure<ClosingOptions>(key, value);

        var failure = Assert.Single(exception.Failures);
        Assert.StartsWith($"{key} must be", failure, StringComparison.Ordinal);
    }

    [Fact]
    public async Task App_does_not_start_with_an_unknown_saf_t_article_group_code()
    {
        var exception = await StartAndExpectValidationFailure<SafTOptions>("SafT:ArticleGroupCodes:Burgers", "4006");

        Assert.StartsWith("SafT:ArticleGroupCodes values must be", Assert.Single(exception.Failures), StringComparison.Ordinal);
    }

    [Fact]
    public async Task App_does_not_start_without_the_close_endpoint_switch()
    {
        var exception = await StartAndExpectValidationFailure<ApiOptions>("Api:PublicCloseEndpointEnabled", "");

        Assert.Equal(["Api:PublicCloseEndpointEnabled must be true or false."], exception.Failures);
    }

    [Theory]
    [InlineData("*")]
    [InlineData("https://*.example.com")]
    [InlineData("https://www.example.com/")]
    [InlineData("www.example.com")]
    public async Task App_does_not_start_with_an_inexact_cors_origin(string origin)
    {
        var exception = await StartAndExpectValidationFailure<ApiOptions>("Api:CorsOrigins:0", origin);

        Assert.StartsWith("Api:CorsOrigins must contain only", Assert.Single(exception.Failures), StringComparison.Ordinal);
    }

    [Fact]
    public async Task App_does_not_start_without_the_demo_switch()
    {
        var exception = await StartAndExpectValidationFailure<DemoOptions>("Demo:Enabled", "");

        Assert.Equal(["Demo:Enabled must be true or false."], exception.Failures);
    }

    [Theory]
    [InlineData("RateLimits:Demo:PerClient", "0")]
    [InlineData("RateLimits:Read:Global", null)]
    public async Task App_does_not_start_without_a_positive_request_limit(string key, string? value)
    {
        var exception = await StartAndExpectValidationFailure<RateLimitOptions>(key, value);

        Assert.StartsWith("RateLimits: PerClient and Global must be positive", Assert.Single(exception.Failures), StringComparison.Ordinal);
    }

    [Fact]
    public async Task App_starts_with_a_32_character_webhook_secret_and_validates_its_options()
    {
        await using var factory = new ApiFactory(UnusedConnectionString, new string('s', 32));
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // Program registers the same validated options as the tests above.
        Assert.NotEmpty(factory.Services.GetServices<IValidateOptions<WebhookOptions>>());
        Assert.NotEmpty(factory.Services.GetServices<IValidateOptions<DatabaseOptions>>());
        Assert.NotEmpty(factory.Services.GetServices<IValidateOptions<VatOptions>>());
        Assert.NotEmpty(factory.Services.GetServices<IValidateOptions<ClosingOptions>>());
        Assert.NotEmpty(factory.Services.GetServices<IValidateOptions<SafTOptions>>());
        Assert.NotEmpty(factory.Services.GetServices<IValidateOptions<ApiOptions>>());
        Assert.NotEmpty(factory.Services.GetServices<IValidateOptions<DemoOptions>>());
        Assert.NotEmpty(factory.Services.GetServices<IValidateOptions<RateLimitOptions>>());
    }

    private static async Task<OptionsValidationException> StartAndExpectValidationFailure<TOptions>(string key, string? value)
    {
        using var host = BuildHost(new Dictionary<string, string?> { [key] = value });

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Equal(typeof(TOptions), exception.OptionsType);
        return exception;
    }

    /// <summary>A host with only the application's options and configuration owned by this host.</summary>
    private static IHost BuildHost(IReadOnlyDictionary<string, string?> overrides)
    {
        var settings = new Dictionary<string, string?>(ValidSettings);
        foreach (var (key, value) in overrides)
        {
            settings[key] = value;
        }

        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddCloseOptions(builder.Configuration);
        return builder.Build();
    }
}
