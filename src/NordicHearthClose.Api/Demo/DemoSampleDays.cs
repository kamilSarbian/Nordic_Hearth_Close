using System.Security.Cryptography;
using System.Text.Json;
using NordicHearthClose.Api.Closing;
using NordicHearthClose.Api.Data;
using NordicHearthClose.Api.Domain;
using NordicHearthClose.Api.Webhooks;

namespace NordicHearthClose.Api.Demo;

/// <summary>
/// Three closed sample days, so a fresh demo instance always has something to export. The rows
/// are inserted directly, already closed, because they must commit together with the reset. The
/// VAT and Z report code is the real one, and the export checks the result like any other day.
/// </summary>
public static class DemoSampleDays
{
    private static readonly TimeOnly CloseTime = new(23, 30);

    private static readonly (TimeOnly PaidAt, string OrderType, (int MenuIndex, int Quantity)[] Items)[][] Days =
    [
        [
            (new(12, 15), "dine_in", [(0, 2), (6, 1), (14, 2)]),
            (new(18, 40), "takeaway", [(8, 2), (13, 2)]),
        ],
        [
            (new(13, 5), "takeaway", [(7, 1), (12, 1)]),
            (new(17, 30), "dine_in", [(3, 2), (9, 2), (12, 2)]),
            (new(20, 10), "dine_in", [(4, 1), (10, 1)]),
        ],
        [
            (new(12, 45), "dine_in", [(1, 1), (5, 1), (14, 1)]),
            (new(19, 20), "takeaway", [(6, 3), (13, 3)]),
        ],
    ];

    /// <summary>Adds Z reports 1-3 for the three days before <paramref name="today"/>.</summary>
    public static void AddTo(CloseDbContext db, DateOnly today, VatPolicy vatPolicy)
    {
        for (var index = 0; index < Days.Length; index++)
        {
            var date = today.AddDays(index - Days.Length);
            var reportNumber = index + 1;
            var transactions = Days[index]
                .Select(order => Transaction(
                    DemoOrders.Create(
                        order.OrderType,
                        Oslo(date, order.PaidAt),
                        [.. order.Items.Select(i => (DemoOrders.Menu[i.MenuIndex], i.Quantity))]),
                    reportNumber,
                    vatPolicy))
                .ToList();

            var report = ZReportBuilder.Build(
                date,
                reportNumber,
                Oslo(date, CloseTime),
                [
                    .. transactions.Select(t => new ReportTransaction(
                        t.BusinessDate,
                        t.OrderType,
                        t.PaymentProvider,
                        t.TotalAmount,
                        [.. t.Lines.Select(l => new ReportLine(l.Category, l.Quantity, l.LineTotalAmount, l.VatRateBps, l.VatAmount, l.NetAmount))])),
                ]);
            db.BusinessDayCloses.Add(new BusinessDayClose
            {
                Id = Guid.CreateVersion7(),
                BusinessDate = date,
                ReportNumber = reportNumber,
                ClosedAt = report.ClosedAt,
                ClosedBy = ClosedBy.Auto,
                TransactionCount = report.TransactionCount,
                GrossTotal = report.GrossTotal,
                ReportJson = ZReportJson.Serialize(report),
            });
            db.SalesTransactions.AddRange(transactions);
        }
    }

    private static SalesTransaction Transaction(byte[] body, int reportNumber, VatPolicy vatPolicy)
    {
        var payload = JsonSerializer.Deserialize<PaymentWebhookPayload>(body, WebhookJson.Options)!;
        var sale = PaymentWebhookValidator.Validate(payload).Event
            ?? throw new InvalidOperationException("A demo sample order does not satisfy the webhook contract.");
        return new SalesTransaction
        {
            Id = Guid.CreateVersion7(),
            EventId = sale.EventId,
            PaymentId = sale.PaymentId,
            PayloadSha256 = Convert.ToHexStringLower(SHA256.HashData(body)),
            PublicOrderNumber = sale.PublicOrderNumber,
            OrderType = sale.OrderType,
            Currency = sale.Currency,
            TotalAmount = sale.TotalAmount,
            PaymentProvider = sale.PaymentProvider,
            OccurredAt = sale.OccurredAt,
            SucceededAt = sale.SucceededAt,
            BusinessDate = BusinessDate.For(sale.SucceededAt),
            // Before the reset, so sample sales do not count towards the demo's limit.
            ReceivedAt = sale.SucceededAt,
            ZReportNumber = reportNumber,
            Lines =
            [
                .. sale.Lines.Select(line =>
                {
                    var vat = vatPolicy.ForLine(sale.OrderType, line.Category, line.LineTotalAmount);
                    return new SalesTransactionLine
                    {
                        Id = Guid.CreateVersion7(),
                        Position = line.Position,
                        Category = line.Category,
                        Name = line.Name,
                        Quantity = line.Quantity,
                        UnitPriceAmount = line.UnitPriceAmount,
                        LineTotalAmount = line.LineTotalAmount,
                        VatRateBps = vat.RateBps,
                        VatAmount = vat.VatAmount,
                        NetAmount = vat.NetAmount,
                    };
                }),
            ],
        };
    }

    private static DateTimeOffset Oslo(DateOnly date, TimeOnly time)
    {
        var local = date.ToDateTime(time, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, BusinessDate.Oslo.GetUtcOffset(local)).ToUniversalTime();
    }
}
