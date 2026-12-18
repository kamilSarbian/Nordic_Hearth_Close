using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NordicHearthClose.Api.Closing;
using NordicHearthClose.Api.Configuration;
using NordicHearthClose.Api.Data;
using NordicHearthClose.Api.Domain;
using NordicHearthClose.Api.SafT;
using NordicHearthClose.Api.Transactions;
using NordicHearthClose.Api.Webhooks;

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
builder.Services.AddScoped<IBusinessDayCloser, BusinessDayCloser>();
builder.Services.AddScoped<SafTExporter>();
// First hosted service: nothing else starts when the database is missing migrations.
builder.Services.AddHostedService<PendingMigrationsGuard>();
builder.Services.AddSingleton<AutoCloseState>();
builder.Services.AddHostedService<AutoCloseService>();

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
    options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});

builder.Services.AddCloseCors();
builder.Services.AddOpenApi();
builder.Services.AddHealthChecks().AddDbContextCheck<CloseDbContext>("postgresql");

var app = builder.Build();

app.UseCors();

app.MapOpenApi();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/openapi/v1.json", "Nordic Hearth Close v1");
    options.RoutePrefix = "swagger";
});

// Liveness runs no checks: the process answers, and the database stays asleep.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health");
app.MapPaymentWebhook();
app.MapTransactions();
app.MapBusinessDays(
    closeEndpointEnabled: app.Services.GetRequiredService<IOptions<ApiOptions>>().Value.PublicCloseEndpointEnabled == true);
app.MapSafT();

app.Run();

/// <summary>Entry point, exposed for WebApplicationFactory.</summary>
public partial class Program;
