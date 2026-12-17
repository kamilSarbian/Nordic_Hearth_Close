using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NordicHearthClose.Api.Closing;
using NordicHearthClose.Api.Configuration;
using NordicHearthClose.Api.Data;
using NordicHearthClose.Api.Domain;
using NordicHearthClose.Api.Transactions;
using NordicHearthClose.Api.Webhooks;

var builder = WebApplication.CreateBuilder(args);

// Both options are validated when the host starts: a missing or short WEBHOOK_SECRET,
// or a missing connection string, stops the application before it serves anything.
builder.Services.AddOptions<WebhookOptions>()
    .Configure<IConfiguration>((options, configuration) =>
        options.Secret = configuration[WebhookOptions.SecretKey] ?? string.Empty)
    .Validate(
        options => options.Secret.Length >= WebhookOptions.MinimumSecretLength,
        $"{WebhookOptions.SecretKey} must be set and at least {WebhookOptions.MinimumSecretLength} characters long.")
    .ValidateOnStart();

builder.Services.AddOptions<DatabaseOptions>()
    .Configure<IConfiguration>((options, configuration) =>
        options.ConnectionString = configuration.GetConnectionString(DatabaseOptions.ConnectionStringName) ?? string.Empty)
    .Validate(
        options => !string.IsNullOrWhiteSpace(options.ConnectionString),
        $"ConnectionStrings:{DatabaseOptions.ConnectionStringName} must be set.")
    .ValidateOnStart();

builder.Services.AddOptions<VatOptions>()
    .Bind(builder.Configuration.GetSection(VatOptions.SectionName))
    .Validate(
        VatOptions.IsValid,
        "Vat:DineInRateBps, Vat:TakeawayRateBps and Vat:StandardRateBps must be set to 0-10000; categories must not be blank.")
    .ValidateOnStart();

builder.Services.AddOptions<ClosingOptions>()
    .Bind(builder.Configuration.GetSection(ClosingOptions.SectionName))
    .Validate(
        ClosingOptions.IsValid,
        "Closing:AutoCloseEnabled must be true or false and Closing:AutoCloseLocalTime must be HH:mm.")
    .ValidateOnStart();

builder.Services.AddDbContext<CloseDbContext>((services, options) =>
    options.UseNpgsql(services.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<WebhookSignatureVerifier>();
builder.Services.AddSingleton<VatPolicy>();
builder.Services.AddScoped<SalesTransactionRecorder>();
builder.Services.AddScoped<IBusinessDayCloser, BusinessDayCloser>();
builder.Services.AddSingleton<AutoCloseState>();
builder.Services.AddHostedService<AutoCloseService>();

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
    options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});

builder.Services.AddOpenApi();
builder.Services.AddHealthChecks().AddDbContextCheck<CloseDbContext>("postgresql");

var app = builder.Build();

app.MapOpenApi();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/openapi/v1.json", "Nordic Hearth Close v1");
    options.RoutePrefix = "swagger";
});

app.MapHealthChecks("/health");
app.MapPaymentWebhook();
app.MapTransactions();
app.MapBusinessDays();

app.Run();

/// <summary>Entry point, exposed for WebApplicationFactory.</summary>
public partial class Program;
