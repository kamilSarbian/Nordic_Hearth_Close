using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NordicHearthClose.Api.Common;
using NordicHearthClose.Api.Configuration;
using NordicHearthClose.Api.Data;
using NordicHearthClose.Api.Domain;
using NordicHearthClose.Api.RateLimiting;

namespace NordicHearthClose.Api.Closing;

/// <summary>409 body for previous_day_not_closed, naming the earliest blocking date.</summary>
public sealed record PreviousDayNotClosedError(string ErrorCode, string Message, DateOnly BusinessDate);

public sealed record LastAutoClose(DateTimeOffset At, IReadOnlyList<DateOnly> BusinessDates);

public sealed record UnreportedTransactions(
    int Count,
    long Gross,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateOnly? EarliestBusinessDate);

/// <summary>GET /api/business-days/status. Null fields are written as null, not omitted.</summary>
public sealed record BusinessDayStatus(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateOnly? LastClosedBusinessDate,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] LastAutoClose? LastAutoClose,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? NextAutoCloseAt,
    UnreportedTransactions Unreported);

/// <summary>409 body for day_before_last_close: closes only move forward.</summary>
public sealed record DayBeforeLastCloseError(string ErrorCode, string Message, DateOnly LastClosedBusinessDate);

public static class BusinessDaysEndpoint
{
    public const string InvalidBusinessDate = "invalid_business_date";
    public const string BusinessDateInFuture = "business_date_in_future";
    public const string BusinessDayNotClosed = "business_day_not_closed";
    public const string PreviousDayNotClosed = "previous_day_not_closed";
    public const string DayBeforeLastClose = "day_before_last_close";

    /// <param name="app">The route builder.</param>
    /// <param name="closeEndpointEnabled">False leaves the close route out: it answers 404 and is not in the OpenAPI document.</param>
    public static IEndpointRouteBuilder MapBusinessDays(this IEndpointRouteBuilder app, bool closeEndpointEnabled)
    {
        var group = app.MapGroup("/api/business-days").WithTags("Business days");

        group.MapGet("/status", GetStatusAsync)
            .WithName("GetBusinessDayStatus")
            .WithRateLimit(RateLimitGroup.Read)
            .WithSummary("Last closed day, last and next automatic close, and transactions not yet in any Z report.")
            .Produces<BusinessDayStatus>();

        if (closeEndpointEnabled)
        {
            group.MapPost("/{date}/close", CloseAsync)
                .WithName("CloseBusinessDay")
                .WithSummary("Close one Europe/Oslo business day (YYYY-MM-DD) and return its immutable Z report.")
                .WithDescription(
                    "201 on the first close; 200 with the byte-identical report on every later call. "
                    + "The report also includes late transactions from already closed earlier days. "
                    + "Closes only move forward: 409 day_before_last_close for an open day on or before the last "
                    + "closed day, 409 previous_day_not_closed when a day in between has unreported transactions.")
                .Produces<ZReportEnvelope>(StatusCodes.Status201Created)
                .Produces<ZReportEnvelope>()
                .Produces<ApiError>(StatusCodes.Status400BadRequest)
                .Produces<PreviousDayNotClosedError>(StatusCodes.Status409Conflict)
                .Produces<DayBeforeLastCloseError>(StatusCodes.Status409Conflict)
                .Produces<ApiError>(StatusCodes.Status422UnprocessableEntity);
        }

        group.MapGet("/{date}/z-report", GetAsync)
            .WithName("GetZReport")
            .WithRateLimit(RateLimitGroup.Read)
            .WithSummary("Return the stored Z report of a closed day plus transactions pending for the next report.")
            .Produces<ZReportEnvelope>()
            .Produces<ApiError>(StatusCodes.Status400BadRequest)
            .Produces<ApiError>(StatusCodes.Status404NotFound);

        return app;
    }

    private static async Task<IResult> CloseAsync(
        string date,
        IBusinessDayCloser closer,
        HttpResponse response,
        CancellationToken cancellationToken)
    {
        if (!TryParse(date, out var businessDate))
        {
            return InvalidDate();
        }

        if (businessDate > closer.TodayInOslo())
        {
            return Results.Json(
                new ApiError(BusinessDateInFuture, "A business day in the future cannot be closed.", "date"),
                statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        var result = await closer.CloseAsync(businessDate, ClosedBy.Manual, cancellationToken);
        switch (result.Status)
        {
            case CloseStatus.PreviousDayNotClosed:
                return Results.Json(
                    new PreviousDayNotClosedError(
                        PreviousDayNotClosed,
                        "An earlier business day with transactions is not closed; close it first.",
                        result.RelatedBusinessDate!.Value),
                    statusCode: StatusCodes.Status409Conflict);
            case CloseStatus.DayBeforeLastClose:
                return Results.Json(
                    new DayBeforeLastCloseError(
                        DayBeforeLastClose,
                        "Closes only move forward; this day is before the last closed business day.",
                        result.RelatedBusinessDate!.Value),
                    statusCode: StatusCodes.Status409Conflict);
            case CloseStatus.Created:
                response.Headers.Location = $"/api/business-days/{date}/z-report";
                return RawJson(result.Body!, StatusCodes.Status201Created);
            default:
                return RawJson(result.Body!, StatusCodes.Status200OK);
        }
    }

    private static async Task<IResult> GetStatusAsync(
        CloseDbContext db,
        IOptions<ClosingOptions> options,
        AutoCloseState state,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var lastClosed = await db.BusinessDayCloses.MaxAsync(c => (DateOnly?)c.BusinessDate, cancellationToken);
        var unreported = await db.SalesTransactions
            .Where(t => t.ZReportNumber == null)
            .GroupBy(_ => 1)
            .Select(g => new UnreportedTransactions(g.Count(), g.Sum(t => t.TotalAmount), g.Min(t => (DateOnly?)t.BusinessDate)))
            .SingleOrDefaultAsync(cancellationToken);

        var enabled = options.Value.AutoCloseEnabled == true;
        var lastRun = enabled ? state.LastRun : null;
        return Results.Ok(new BusinessDayStatus(
            lastClosed,
            lastRun is null ? null : new LastAutoClose(lastRun.At, lastRun.BusinessDates),
            enabled ? AutoCloseSchedule.NextRun(timeProvider.GetUtcNow(), options.Value.LocalTime, BusinessDate.Oslo) : null,
            unreported ?? new UnreportedTransactions(0, 0, null)));
    }

    private static async Task<IResult> GetAsync(string date, IBusinessDayCloser closer, CancellationToken cancellationToken)
    {
        if (!TryParse(date, out var businessDate))
        {
            return InvalidDate();
        }

        var body = await closer.GetAsync(businessDate, cancellationToken);
        return body is null
            ? Results.Json(new ApiError(BusinessDayNotClosed, "This business day is not closed.", "date"), statusCode: StatusCodes.Status404NotFound)
            : RawJson(body, StatusCodes.Status200OK);
    }

    // The stored snapshot is written verbatim; re-serializing could change its bytes.
    private static IResult RawJson(string json, int statusCode) =>
        Results.Text(json, "application/json", Encoding.UTF8, statusCode);

    private static bool TryParse(string value, out DateOnly date) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static IResult InvalidDate() =>
        Results.Json(new ApiError(InvalidBusinessDate, "date must be YYYY-MM-DD.", "date"), statusCode: StatusCodes.Status400BadRequest);
}
