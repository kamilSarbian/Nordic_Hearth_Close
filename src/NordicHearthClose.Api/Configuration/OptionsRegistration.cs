using System.Globalization;

namespace NordicHearthClose.Api.Configuration;

/// <summary>
/// Every configuration option of the API, bound and validated at startup. Shared by Program and
/// the startup tests, so the tests check exactly the rules the application uses. Each rule has
/// its own message naming its configuration key.
/// </summary>
public static class OptionsRegistration
{
    public static IServiceCollection AddCloseOptions(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<WebhookOptions>()
            .Configure(options => options.Secret = configuration[WebhookOptions.SecretKey] ?? string.Empty)
            .Validate(
                options => options.Secret.Length >= WebhookOptions.MinimumSecretLength,
                $"{WebhookOptions.SecretKey} must be set and at least {WebhookOptions.MinimumSecretLength} characters long.")
            .ValidateOnStart();

        services.AddOptions<DatabaseOptions>()
            .Configure(options =>
                options.ConnectionString = configuration.GetConnectionString(DatabaseOptions.ConnectionStringName) ?? string.Empty)
            .Validate(
                options => !string.IsNullOrWhiteSpace(options.ConnectionString),
                $"ConnectionStrings:{DatabaseOptions.ConnectionStringName} must be set.")
            .ValidateOnStart();

        services.AddOptions<VatOptions>()
            .Bind(configuration.GetSection(VatOptions.SectionName))
            .Validate(options => IsRate(options.DineInRateBps), "Vat:DineInRateBps must be set to 0-10000.")
            .Validate(options => IsRate(options.TakeawayRateBps), "Vat:TakeawayRateBps must be set to 0-10000.")
            .Validate(options => IsRate(options.StandardRateBps), "Vat:StandardRateBps must be set to 0-10000.")
            .Validate(
                options => options.StandardRateCategories.TrueForAll(c => !string.IsNullOrWhiteSpace(c)),
                "Vat:StandardRateCategories must not contain blank categories.")
            .ValidateOnStart();

        services.AddOptions<ClosingOptions>()
            .Bind(configuration.GetSection(ClosingOptions.SectionName))
            .Validate(options => options.AutoCloseEnabled is not null, "Closing:AutoCloseEnabled must be true or false.")
            .Validate(
                options => TimeOnly.TryParseExact(
                    options.AutoCloseLocalTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
                "Closing:AutoCloseLocalTime must be HH:mm (24-hour, e.g. 03:00).")
            .ValidateOnStart();

        services.AddOptions<SafTOptions>()
            .Bind(configuration.GetSection(SafTOptions.SectionName))
            .Validate(
                options => options.ArticleGroupCodes.Values.All(SafTOptions.IsArticleGroupCode),
                "SafT:ArticleGroupCodes values must be codes from the official list (04001-04021 or 04999).")
            .ValidateOnStart();

        services.AddOptions<ApiOptions>()
            .Bind(configuration.GetSection(ApiOptions.SectionName))
            .Validate(
                options => options.PublicCloseEndpointEnabled is not null,
                "Api:PublicCloseEndpointEnabled must be true or false.")
            .Validate(
                options => options.CorsOrigins.TrueForAll(ApiOptions.IsOrigin),
                "Api:CorsOrigins must contain only exact http(s) origins, e.g. https://www.example.com.")
            .ValidateOnStart();

        services.AddOptions<DemoOptions>()
            .Bind(configuration.GetSection(DemoOptions.SectionName))
            .Validate(options => options.Enabled is not null, "Demo:Enabled must be true or false.")
            .ValidateOnStart();

        services.AddOptions<RateLimitOptions>()
            .Bind(configuration.GetSection(RateLimitOptions.SectionName))
            .Validate(
                options => options.All.All(limit => limit is { PerClient: > 0, Global: > 0 }),
                "RateLimits: PerClient and Global must be positive in Demo, Close, Export and Read.")
            .ValidateOnStart();

        return services;
    }

    private static bool IsRate(int? bps) => bps is >= 0 and <= 10_000;
}
