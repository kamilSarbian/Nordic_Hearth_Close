using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NordicHearthClose.Api.Closing;
using NordicHearthClose.Api.Common;
using NordicHearthClose.Api.Configuration;
using NordicHearthClose.Api.Data;
using NordicHearthClose.Api.RateLimiting;
using NordicHearthClose.Api.SafT;
using NordicHearthClose.Api.Webhooks;

namespace NordicHearthClose.Api.Demo;

/// <summary>What the webhook answered, wrapped in a 200 because a 401 is an expected result here.</summary>
public sealed record DemoWebhookResponse(int WebhookStatus, object WebhookBody);

/// <summary>201 with a new Z report or 200 with the existing one, plus the time of the next reset.</summary>
public sealed record DemoCloseResponse(int CloseStatus, JsonElement CloseBody, DateTimeOffset NextResetAt);

public sealed record DemoExportResponse(string FileName, string XsdValidation, string Xml);

public sealed record DemoZReport(int ReportNumber, DateOnly BusinessDate, int TransactionCount, long GrossTotal);

public sealed record DemoStatusResponse(
    DateTimeOffset LastResetAt,
    DateTimeOffset NextResetAt,
    int TransactionsSinceReset,
    int TransactionLimit,
    IReadOnlyList<DemoZReport> ZReports,
    string XsdValidation,
    string Note);

/// <summary>
/// The public demo. A client chooses only which action to run: the server makes the order, signs
/// it and sends it through <see cref="PaymentWebhookProcessor"/>, in process, not over HTTP.
/// </summary>
public static class DemoEndpoints
{
    public const int TransactionLimit = 100;
    public const int ExportDays = 31;
    public const string SendOrderFirst = "send_order_first";
    public const string DemoCapacityReached = "demo_capacity_reached";

    /// <summary>Status only: the XSD is loaded, so the next export is validated.</summary>
    public const string XsdAvailable = "available";

    public const string Note =
        "Z reports are immutable within one demo instance; the instance is recreated nightly and 15 minutes after a demo close.";

    public static IEndpointRouteBuilder MapDemo(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/demo").WithTags("Demo");

        group.MapPost("/send-order", SendOrderAsync)
            .WithName("DemoSendOrder")
            .WithRateLimit(RateLimitGroup.Demo)
            .WithSummary("Make a random order, sign it and send it through the webhook code.")
            .Produces<DemoWebhookResponse>()
            .Produces<ApiError>(StatusCodes.Status409Conflict)
            .Produces<ApiError>(StatusCodes.Status429TooManyRequests);

        group.MapPost("/resend", ResendAsync)
            .WithName("DemoResend")
            .WithRateLimit(RateLimitGroup.Demo)
            .WithSummary("Send the last demo order again, byte for byte, with a new signature.")
            .Produces<DemoWebhookResponse>()
            .Produces<ApiError>(StatusCodes.Status409Conflict)
            .Produces<ApiError>(StatusCodes.Status429TooManyRequests);

        group.MapPost("/send-bad-signature", SendBadSignatureAsync)
            .WithName("DemoSendBadSignature")
            .WithRateLimit(RateLimitGroup.Demo)
            .WithSummary("Send an order signed with a wrong key; the webhook code answers 401 and stores nothing.")
            .Produces<DemoWebhookResponse>()
            .Produces<ApiError>(StatusCodes.Status429TooManyRequests);

        group.MapPost("/close-today", CloseTodayAsync)
            .WithName("DemoCloseToday")
            .WithRateLimit(RateLimitGroup.Close)
            .WithSummary("Close today (Europe/Oslo) and any earlier day still open. The demo resets 15 minutes later.")
            .Produces<DemoCloseResponse>()
            .Produces<ApiError>(StatusCodes.Status429TooManyRequests);

        group.MapGet("/export", ExportAsync)
            .WithName("DemoExport")
            .WithRateLimit(RateLimitGroup.Export)
            .WithSummary("The closed days of this demo instance as SAF-T XML, validated against the official XSD.")
            .Produces<DemoExportResponse>()
            .Produces<ApiError>(StatusCodes.Status429TooManyRequests)
            .Produces<ApiError>(StatusCodes.Status500InternalServerError);

        group.MapGet("/status", GetStatusAsync)
            .WithName("DemoStatus")
            .WithRateLimit(RateLimitGroup.Read)
            .WithSummary("Resets, usage and Z reports of this demo instance.")
            .Produces<DemoStatusResponse>()
            .Produces<ApiError>(StatusCodes.Status429TooManyRequests);

        return app;
    }

    private static async Task<IResult> SendOrderAsync(
        DemoResetter resetter,
        PaymentWebhookProcessor processor,
        LastDemoOrder lastOrder,
        IOptions<WebhookOptions> options,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var instance = await resetter.EnsureCurrentAsync(cancellationToken);
        var body = DemoOrders.CreateRandom(timeProvider.GetUtcNow());
        var result = await SendAsync(processor, body, options.Value.Secret, instance, timeProvider, cancellationToken);
        if (result is { StatusCode: StatusCodes.Status201Created })
        {
            lastOrder.Set(body, instance.LastResetAt);
        }

        return Respond(result);
    }

    private static async Task<IResult> ResendAsync(
        DemoResetter resetter,
        PaymentWebhookProcessor processor,
        LastDemoOrder lastOrder,
        IOptions<WebhookOptions> options,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var instance = await resetter.EnsureCurrentAsync(cancellationToken);
        return lastOrder.Get(instance.LastResetAt) is { } body
            ? Respond(await SendAsync(processor, body, options.Value.Secret, instance, timeProvider, cancellationToken))
            : Refuse(SendOrderFirst, "There is no order to send again. Send an order first.");
    }

    private static async Task<IResult> SendBadSignatureAsync(
        DemoResetter resetter,
        PaymentWebhookProcessor processor,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var instance = await resetter.EnsureCurrentAsync(cancellationToken);
        var wrongSecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var body = DemoOrders.CreateRandom(timeProvider.GetUtcNow());
        return Respond(await SendAsync(processor, body, wrongSecret, instance, timeProvider, cancellationToken));
    }

    private static async Task<IResult> CloseTodayAsync(
        DemoResetter resetter,
        DemoResetService resetService,
        IBusinessDayCloser closer,
        CancellationToken cancellationToken)
    {
        await resetter.EnsureCurrentAsync(cancellationToken);
        var today = closer.TodayInOslo();
        var result = await closer.CloseAsync(today, ClosedBy.Manual, cancellationToken);

        // Between midnight and the automatic close at 03:00, yesterday may still be open. Closes
        // only move forward, so this ends.
        while (result is { Status: CloseStatus.PreviousDayNotClosed, RelatedBusinessDate: { } openDay })
        {
            await closer.CloseAsync(openDay, ClosedBy.Manual, cancellationToken);
            result = await closer.CloseAsync(today, ClosedBy.Manual, cancellationToken);
        }

        if (result.Body is null)
        {
            throw new InvalidOperationException($"Today could not be closed: {result.Status}.");
        }

        resetService.ScheduleChanged();
        var instance = await resetter.ReadStateAsync(cancellationToken);
        using var body = JsonDocument.Parse(result.Body);
        return Results.Ok(new DemoCloseResponse(
            result.Status == CloseStatus.Created ? StatusCodes.Status201Created : StatusCodes.Status200OK,
            body.RootElement.Clone(),
            instance!.NextResetAt));
    }

    private static async Task<IResult> ExportAsync(
        DemoResetter resetter,
        SafTExporter exporter,
        CashRegisterXsd xsd,
        CloseDbContext db,
        ILogger<SafTExporter> logger,
        CancellationToken cancellationToken)
    {
        await resetter.EnsureCurrentAsync(cancellationToken);

        // The shared closing lock keeps a reset from emptying the tables halfway through.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock_shared({AdvisoryLocks.ClosingClass}, {AdvisoryLocks.ClosingObject})",
            cancellationToken);

        // A reset leaves three closed days, so there is always a last one. A file covers one
        // calendar year, so in the first days of January December is left out.
        var last = await db.BusinessDayCloses.MaxAsync(c => c.BusinessDate, cancellationToken);
        var earliest = last.AddDays(1 - ExportDays);
        if (earliest.Year != last.Year)
        {
            earliest = new DateOnly(last.Year, 1, 1);
        }

        var first = await db.BusinessDayCloses
            .Where(c => c.BusinessDate >= earliest)
            .MinAsync(c => c.BusinessDate, cancellationToken);
        try
        {
            var file = await exporter.ExportAsync(first, last, cancellationToken);
            return Results.Ok(new DemoExportResponse(
                file!.FileName,
                xsd.Validate(file.Content),
                Encoding.UTF8.GetString(file.Content)));
        }
        catch (SafTExportException exception)
        {
            logger.LogError(exception, "SAF-T export refused");
            return Results.Json(
                new ApiError(SafTEndpoint.ExportInconsistent, "The stored data is not consistent, so no file was produced."),
                statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    private static async Task<IResult> GetStatusAsync(
        DemoResetter resetter,
        CashRegisterXsd xsd,
        CloseDbContext db,
        CancellationToken cancellationToken)
    {
        var instance = await resetter.EnsureCurrentAsync(cancellationToken);
        var transactions = await db.SalesTransactions.CountAsync(t => t.ReceivedAt >= instance.LastResetAt, cancellationToken);
        var reports = await db.BusinessDayCloses
            .OrderBy(c => c.ReportNumber)
            .Select(c => new DemoZReport(c.ReportNumber, c.BusinessDate, c.TransactionCount, c.GrossTotal))
            .ToListAsync(cancellationToken);
        return Results.Ok(new DemoStatusResponse(
            instance.LastResetAt,
            instance.NextResetAt,
            transactions,
            TransactionLimit,
            reports,
            xsd.IsAvailable ? XsdAvailable : XsdValidation.Unavailable,
            Note));
    }

    private static Task<WebhookResult?> SendAsync(
        PaymentWebhookProcessor processor,
        byte[] body,
        string secret,
        DemoInstanceState instance,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var timestamp = timeProvider.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var signature = "sha256=" + Convert.ToHexStringLower(WebhookSignatureVerifier.ComputeSignature(secret, timestamp, body));
        return processor.ProcessAsync(
            timestamp, signature, body, new DemoCapacity(TransactionLimit, instance.LastResetAt), cancellationToken);
    }

    private static IResult Respond(WebhookResult? result) => result is null
        ? Refuse(DemoCapacityReached, $"This demo instance already holds {TransactionLimit} orders. It is emptied at the next reset.")
        : Results.Ok(new DemoWebhookResponse(result.StatusCode, result.Body));

    /// <summary>The demo itself refused, so there is no webhook answer to wrap.</summary>
    private static IResult Refuse(string code, string message) =>
        Results.Json(new ApiError(code, message), statusCode: StatusCodes.Status409Conflict);
}
