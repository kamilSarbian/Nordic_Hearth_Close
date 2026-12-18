using System.Globalization;
using Microsoft.EntityFrameworkCore;
using NordicHearthClose.Api.Common;
using NordicHearthClose.Api.Data;
using NordicHearthClose.Api.RateLimiting;

namespace NordicHearthClose.Api.Transactions;

public sealed record TransactionLineResponse(
    int Position,
    string Category,
    string Name,
    int Quantity,
    long UnitPriceAmount,
    long LineTotalAmount,
    int VatRateBps,
    long VatAmount,
    long NetAmount);

public sealed record TransactionResponse(
    Guid TransactionId,
    Guid EventId,
    Guid PaymentId,
    string PublicOrderNumber,
    string OrderType,
    string Currency,
    long TotalAmount,
    string PaymentProvider,
    DateTimeOffset OccurredAt,
    DateTimeOffset SucceededAt,
    DateOnly BusinessDate,
    DateTimeOffset ReceivedAt,
    bool ReceivedAfterClose,
    int? ZReportNumber,
    IReadOnlyList<TransactionLineResponse> Lines);

public sealed record TransactionListResponse(DateOnly BusinessDate, int Count, IReadOnlyList<TransactionResponse> Transactions);

public static class TransactionsEndpoint
{
    public static IEndpointRouteBuilder MapTransactions(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/transactions", ListAsync)
            .WithName("ListTransactions")
            .WithTags("Transactions")
            .WithRateLimit(RateLimitGroup.Read)
            .WithSummary("List recorded sales transactions for one Europe/Oslo business date (YYYY-MM-DD).")
            .Produces<TransactionListResponse>()
            .Produces<ApiError>(StatusCodes.Status400BadRequest);
        return app;
    }

    private static async Task<IResult> ListAsync(string? businessDate, CloseDbContext db, CancellationToken cancellationToken)
    {
        if (!DateOnly.TryParseExact(businessDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return Results.Json(
                new ApiError("invalid_business_date", "businessDate must be YYYY-MM-DD.", "businessDate"),
                statusCode: StatusCodes.Status400BadRequest);
        }

        var transactions = await db.SalesTransactions
            .AsNoTracking()
            .Where(t => t.BusinessDate == date)
            .OrderBy(t => t.SucceededAt)
            .ThenBy(t => t.Id)
            .Select(t => new TransactionResponse(
                t.Id,
                t.EventId,
                t.PaymentId,
                t.PublicOrderNumber,
                t.OrderType,
                t.Currency,
                t.TotalAmount,
                t.PaymentProvider,
                t.OccurredAt,
                t.SucceededAt,
                t.BusinessDate,
                t.ReceivedAt,
                t.ReceivedAfterClose,
                t.ZReportNumber,
                t.Lines
                    .OrderBy(l => l.Position)
                    .Select(l => new TransactionLineResponse(
                        l.Position,
                        l.Category,
                        l.Name,
                        l.Quantity,
                        l.UnitPriceAmount,
                        l.LineTotalAmount,
                        l.VatRateBps,
                        l.VatAmount,
                        l.NetAmount))
                    .ToList()))
            .ToListAsync(cancellationToken);

        return Results.Ok(new TransactionListResponse(date, transactions.Count, transactions));
    }
}
