using System.Globalization;
using NordicHearthClose.Api.Common;

namespace NordicHearthClose.Api.Closing;

public static class BusinessDaysEndpoint
{
    public const string InvalidBusinessDate = "invalid_business_date";
    public const string BusinessDateInFuture = "business_date_in_future";
    public const string BusinessDayNotClosed = "business_day_not_closed";

    public static IEndpointRouteBuilder MapBusinessDays(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/business-days").WithTags("Business days");

        group.MapPost("/{date}/close", CloseAsync)
            .WithName("CloseBusinessDay")
            .WithSummary("Close one Europe/Oslo business day (YYYY-MM-DD) and return its immutable Z report.")
            .WithDescription("201 on the first close; 200 with the same report (same report_number) on every later call.")
            .Produces<ZReportResponse>(StatusCodes.Status201Created)
            .Produces<ZReportResponse>()
            .Produces<ApiError>(StatusCodes.Status400BadRequest)
            .Produces<ApiError>(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/{date}/z-report", GetAsync)
            .WithName("GetZReport")
            .WithSummary("Return the stored Z report of a closed business day plus late_transaction_count.")
            .Produces<ZReportResponse>()
            .Produces<ApiError>(StatusCodes.Status400BadRequest)
            .Produces<ApiError>(StatusCodes.Status404NotFound);

        return app;
    }

    private static async Task<IResult> CloseAsync(string date, BusinessDayCloser closer, CancellationToken cancellationToken)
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

        var result = await closer.CloseAsync(businessDate, cancellationToken);
        var body = ZReportResponse.From(result.Report, result.LateTransactionCount);
        return result.Created
            ? Results.Created($"/api/business-days/{date}/z-report", body)
            : Results.Ok(body);
    }

    private static async Task<IResult> GetAsync(string date, BusinessDayCloser closer, CancellationToken cancellationToken)
    {
        if (!TryParse(date, out var businessDate))
        {
            return InvalidDate();
        }

        var report = await closer.GetAsync(businessDate, cancellationToken);
        return report is null
            ? Results.Json(new ApiError(BusinessDayNotClosed, "This business day is not closed.", "date"), statusCode: StatusCodes.Status404NotFound)
            : Results.Ok(report);
    }

    private static bool TryParse(string value, out DateOnly date) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static IResult InvalidDate() =>
        Results.Json(new ApiError(InvalidBusinessDate, "date must be YYYY-MM-DD.", "date"), statusCode: StatusCodes.Status400BadRequest);
}
