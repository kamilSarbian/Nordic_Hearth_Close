using System.Globalization;
using NordicHearthClose.Api.Common;
using NordicHearthClose.Api.RateLimiting;

namespace NordicHearthClose.Api.SafT;

public static class SafTEndpoint
{
    public const int MaxRangeDays = 31;
    public const string InvalidDate = "invalid_date";
    public const string InvalidDateRange = "invalid_date_range";
    public const string DateRangeTooLong = "date_range_too_long";
    public const string RangeCrossesFiscalYear = "range_crosses_fiscal_year";
    public const string NoClosedDaysInRange = "no_closed_days_in_range";
    public const string ExportInconsistent = "export_inconsistent";

    public static IEndpointRouteBuilder MapSafT(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/saf-t/cash-register", ExportAsync)
            .WithName("ExportSafTCashRegister")
            .WithTags("SAF-T")
            .WithRateLimit(RateLimitGroup.Export)
            .WithSummary("Download closed days (Z report business dates, YYYY-MM-DD) as SAF-T Cash Register 1.00 XML.")
            .WithDescription(
                "Unsigned portfolio demo of a fictitious company, not for submission. Contains the Z reports "
                + $"of the range (at most {MaxRangeDays} days within one calendar year) and exactly the transactions they include.")
            .Produces(StatusCodes.Status200OK, contentType: "application/xml")
            .Produces<ApiError>(StatusCodes.Status400BadRequest)
            .Produces<ApiError>(StatusCodes.Status422UnprocessableEntity)
            .Produces<ApiError>(StatusCodes.Status500InternalServerError);
        return app;
    }

    private static async Task<IResult> ExportAsync(
        string? from,
        string? to,
        SafTExporter exporter,
        ILogger<SafTExporter> logger,
        CancellationToken cancellationToken)
    {
        if (!TryParse(from, out var start))
        {
            return Error(StatusCodes.Status400BadRequest, InvalidDate, "from must be YYYY-MM-DD.", "from");
        }

        if (!TryParse(to, out var end))
        {
            return Error(StatusCodes.Status400BadRequest, InvalidDate, "to must be YYYY-MM-DD.", "to");
        }

        if (start > end)
        {
            return Error(StatusCodes.Status400BadRequest, InvalidDateRange, "from must not be after to.", "from");
        }

        if (end.DayNumber - start.DayNumber + 1 > MaxRangeDays)
        {
            return Error(StatusCodes.Status400BadRequest, DateRangeTooLong, $"The range can cover at most {MaxRangeDays} days.", "to");
        }

        // The file has one fiscalYear, so it cannot describe two.
        if (start.Year != end.Year)
        {
            return Error(StatusCodes.Status400BadRequest, RangeCrossesFiscalYear, "from and to must be in the same calendar year.", "to");
        }

        try
        {
            var file = await exporter.ExportAsync(start, end, cancellationToken);
            return file is null
                ? Error(StatusCodes.Status422UnprocessableEntity, NoClosedDaysInRange, "No business day in this range is closed.")
                : Results.File(file.Content, "application/xml; charset=utf-8", file.FileName);
        }
        catch (SafTExportException exception)
        {
            logger.LogError(exception, "SAF-T export refused");
            return Error(
                StatusCodes.Status500InternalServerError,
                ExportInconsistent,
                "The stored data is not consistent, so no file was produced.");
        }
    }

    private static bool TryParse(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static IResult Error(int statusCode, string code, string message, string? field = null) =>
        Results.Json(new ApiError(code, message, field), statusCode: statusCode);
}
