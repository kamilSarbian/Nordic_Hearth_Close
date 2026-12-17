using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace NordicHearthClose.Tests.Infrastructure;

/// <summary>Hosts the real API in memory with explicit configuration overrides.</summary>
public sealed class ApiFactory(string connectionString, string? webhookSecret) : WebApplicationFactory<Program>
{
    public const string ValidSecret = "test-secret-0123456789-abcdefghij-KLMNOP";

    /// <summary>Everything the API logged, at every level, including EF Core.</summary>
    public CapturingLoggerProvider Logs { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Default"] = connectionString,
                // Added last, so it also overrides a WEBHOOK_SECRET set in the machine's environment.
                ["WEBHOOK_SECRET"] = webhookSecret ?? string.Empty,
            }));
        builder.ConfigureServices(services => services.AddSingleton<ILoggerProvider>(Logs));
    }
}
