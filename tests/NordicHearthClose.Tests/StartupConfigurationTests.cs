using System.Net;
using Microsoft.Extensions.Options;
using NordicHearthClose.Tests.Infrastructure;

namespace NordicHearthClose.Tests;

/// <summary>Startup validation runs before any database access, so no container is needed.</summary>
public sealed class StartupConfigurationTests
{
    // Never connected to: the host must refuse to start before touching the database.
    private const string UnusedConnectionString = "Host=127.0.0.1;Port=1;Database=unused;Username=unused";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("too-short-secret")]
    [InlineData("0123456789012345678901234567890")] // 31 characters
    public void App_does_not_start_without_a_32_character_webhook_secret(string? secret)
    {
        using var factory = new ApiFactory(UnusedConnectionString, secret);

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        var validation = FindInChain<OptionsValidationException>(exception);
        Assert.NotNull(validation);
        Assert.Contains("WEBHOOK_SECRET", validation.Message);
    }

    [Theory]
    [InlineData("Vat:DineInRateBps", "10001")]
    [InlineData("Vat:TakeawayRateBps", "-1")]
    [InlineData("Vat:StandardRateBps", "")]
    public void App_does_not_start_with_an_invalid_vat_rule(string key, string value)
    {
        using var factory = new ApiFactory(UnusedConnectionString, ApiFactory.ValidSecret, new Dictionary<string, string?> { [key] = value });

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        var validation = FindInChain<OptionsValidationException>(exception);
        Assert.NotNull(validation);
        Assert.Contains("Vat:", validation.Message);
    }

    [Theory]
    [InlineData("Closing:AutoCloseLocalTime", "3:00")]
    [InlineData("Closing:AutoCloseLocalTime", "25:00")]
    [InlineData("Closing:AutoCloseLocalTime", "")]
    [InlineData("Closing:AutoCloseEnabled", "")]
    public void App_does_not_start_with_an_invalid_closing_schedule(string key, string value)
    {
        using var factory = new ApiFactory(UnusedConnectionString, ApiFactory.ValidSecret, new Dictionary<string, string?> { [key] = value });

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        var validation = FindInChain<OptionsValidationException>(exception);
        Assert.NotNull(validation);
        Assert.Contains("Closing:", validation.Message);
    }

    [Fact]
    public async Task App_starts_with_a_32_character_webhook_secret()
    {
        await using var factory = new ApiFactory(UnusedConnectionString, new string('s', 32));
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static T? FindInChain<T>(Exception? exception)
        where T : Exception
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is T match)
            {
                return match;
            }

            if (current is AggregateException aggregate)
            {
                foreach (var inner in aggregate.InnerExceptions)
                {
                    if (FindInChain<T>(inner) is { } nested)
                    {
                        return nested;
                    }
                }
            }
        }

        return null;
    }
}
