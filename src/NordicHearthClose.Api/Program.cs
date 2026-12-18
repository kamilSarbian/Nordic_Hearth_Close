using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NordicHearthClose.Api.Closing;
using NordicHearthClose.Api.Configuration;
using NordicHearthClose.Api.Data;
using NordicHearthClose.Api.Demo;
using NordicHearthClose.Api.Domain;
using NordicHearthClose.Api.RateLimiting;
using NordicHearthClose.Api.SafT;
using NordicHearthClose.Api.Transactions;
using NordicHearthClose.Api.Webhooks;

try
{
    var builder = WebApplication.CreateBuilder(args);

    // All options are validated when the host starts: an invalid WEBHOOK_SECRET, connection
    // string, VAT rule, closing schedule, SAF-T mapping or API setting stops the application
    // before it serves anything.
    builder.Services.AddCloseOptions(builder.Configuration);

    builder.Services.AddDbContext<CloseDbContext>((services, options) =>
        options.UseNpgsql(services.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString));

    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddSingleton<WebhookSignatureVerifier>();
    builder.Services.AddSingleton<VatPolicy>();
    builder.Services.AddScoped<SalesTransactionRecorder>();
    builder.Services.AddScoped<PaymentWebhookProcessor>();
    builder.Services.AddScoped<IBusinessDayCloser, BusinessDayCloser>();
    builder.Services.AddScoped<SafTExporter>();
    // First hosted service: nothing else starts when the database is missing migrations.
    builder.Services.AddHostedService<PendingMigrationsGuard>();
    builder.Services.AddDemo();
    builder.Services.AddSingleton<AutoCloseState>();
    builder.Services.AddHostedService<AutoCloseService>();

    builder.Services.ConfigureHttpJsonOptions(options =>
    {
        options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
        options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    });

    builder.Services.AddCloseCors();
    builder.Services.AddCloseRateLimiting();
    builder.Services.AddOpenApi();
    builder.Services.AddHealthChecks().AddDbContextCheck<CloseDbContext>("postgresql");

    var app = builder.Build();

    // CORS first, so that a browser can also read a 429.
    app.UseCors();
    app.UseRateLimiter();

    app.MapOpenApi();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/openapi/v1.json", "Nordic Hearth Close v1");
        options.RoutePrefix = "swagger";
    });

    // Liveness runs no checks: the process answers, and the database stays asleep.
    app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
    app.MapHealthChecks("/health").WithRateLimit(RateLimitGroup.Read);
    app.MapPaymentWebhook();
    app.MapTransactions();
    app.MapBusinessDays(
        closeEndpointEnabled: app.Services.GetRequiredService<IOptions<ApiOptions>>().Value.PublicCloseEndpointEnabled == true);
    app.MapSafT();
    if (app.Services.GetRequiredService<IOptions<DemoOptions>>().Value.Enabled == true)
    {
        app.MapDemo();
    }

    app.Run();
    return 0;
}
// Only when this assembly is the process: the tests and dotnet-ef host it and need the exception.
catch (Exception exception) when (Assembly.GetEntryAssembly() == typeof(Program).Assembly)
{
    // An unhandled exception ends in abort(). As PID 1 in a container the process cannot be
    // killed by its own SIGABRT, so abort() falls through to a segmentation fault: exit code 139.
    Console.Error.WriteLine($"Startup failed: {exception.GetType().Name}: {exception.Message}");
    return 1;
}

/// <summary>Entry point, exposed for WebApplicationFactory.</summary>
public partial class Program;
