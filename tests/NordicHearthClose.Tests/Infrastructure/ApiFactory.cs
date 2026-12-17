using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace NordicHearthClose.Tests.Infrastructure;

/// <summary>Hosts the real API in memory with explicit configuration overrides.</summary>
public sealed class ApiFactory(string connectionString, string? webhookSecret) : WebApplicationFactory<Program>
{
    public const string ValidSecret = "test-secret-0123456789-abcdefghij-KLMNOP";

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
    }
}
