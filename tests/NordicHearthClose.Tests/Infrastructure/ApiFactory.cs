using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace NordicHearthClose.Tests.Infrastructure;

/// <summary>
/// Hosts the real API in memory with explicit configuration overrides. The automatic close
/// service and the demo are disabled, and request limits are out of reach, unless a test sets them.
/// </summary>
public sealed class ApiFactory(
    string connectionString,
    string? webhookSecret,
    IReadOnlyDictionary<string, string?>? extraSettings = null,
    TimeProvider? timeProvider = null,
    Action<IServiceCollection>? configureServices = null,
    string environment = "Testing") : WebApplicationFactory<Program>
{
    public const string ValidSecret = "test-secret-0123456789-abcdefghij-KLMNOP";

    /// <summary>Everything the API logged, at every level, including EF Core.</summary>
    public CapturingLoggerProvider Logs { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = connectionString,
                // Added last, so it also overrides a WEBHOOK_SECRET set in the machine's environment.
                ["WEBHOOK_SECRET"] = webhookSecret ?? string.Empty,
                ["Closing:AutoCloseEnabled"] = "false",
                ["Demo:Enabled"] = "false",
            };
            foreach (var group in new[] { "Demo", "Close", "Export", "Read" })
            {
                settings[$"RateLimits:{group}:PerClient"] = "100000";
                settings[$"RateLimits:{group}:Global"] = "100000";
            }

            foreach (var (key, value) in extraSettings ?? new Dictionary<string, string?>())
            {
                settings[key] = value;
            }

            configuration.AddInMemoryCollection(settings);
        });
        builder.ConfigureServices(services => services.AddSingleton<ILoggerProvider>(Logs));
        builder.ConfigureTestServices(services =>
        {
            if (timeProvider is not null)
            {
                services.AddSingleton(timeProvider);
            }

            configureServices?.Invoke(services);
        });
    }
}
