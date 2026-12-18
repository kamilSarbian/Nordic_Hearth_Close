using Microsoft.EntityFrameworkCore;
using NordicHearthClose.Api.Data;
using NordicHearthClose.Api.Domain;

namespace NordicHearthClose.Api.Webhooks;

public enum RecordStatus
{
    Created,
    DuplicateEvent,
    EventPayloadMismatch,
    PaymentAlreadyRecorded,
    CapacityReached,
}

/// <summary>At most <see cref="Limit"/> transactions received at or after <see cref="Since"/>.</summary>
public sealed record DemoCapacity(int Limit, DateTimeOffset Since);

public sealed record RecordResult(RecordStatus Status, Guid? TransactionId);

/// <summary>
/// Inserts a sales transaction with INSERT ... ON CONFLICT DO NOTHING, so PostgreSQL's
/// unique indexes decide idempotency and a duplicate never raises an exception.
/// There is deliberately no "does it exist?" query before the insert.
/// </summary>
public sealed class SalesTransactionRecorder(CloseDbContext db, VatPolicy vatPolicy, TimeProvider timeProvider)
{
    public async Task<RecordResult> RecordAsync(
        ValidatedPaymentEvent paymentEvent,
        string payloadSha256,
        DemoCapacity? capacity,
        CancellationToken cancellationToken)
    {
        var transactionId = Guid.CreateVersion7();
        var occurredAt = paymentEvent.OccurredAt.ToUniversalTime();
        var succeededAt = paymentEvent.SucceededAt.ToUniversalTime();
        var businessDate = BusinessDate.For(paymentEvent.SucceededAt);
        var receivedAt = timeProvider.GetUtcNow();

        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            // Shared closing lock: a concurrent close (exclusive) runs either entirely before this
            // insert, which then sees the close row and is flagged late, or entirely after it.
            // Closes only move forward, so "late" means business_date <= the last closed date.
            await db.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock_shared({AdvisoryLocks.ClosingClass}, {AdvisoryLocks.ClosingObject})",
                cancellationToken);

            // No conflict target: covers ux_sales_transactions_event_id and
            // ux_sales_transactions_payment_id. If a concurrent insert of the same key is
            // still uncommitted, PostgreSQL waits for it and then skips this row.
            var inserted = await db.Database
                .SqlQuery<Guid>($"""
                    INSERT INTO sales_transactions
                        (id, event_id, payment_id, payload_sha256, public_order_number, order_type,
                         currency, total_amount, payment_provider, occurred_at, succeeded_at,
                         business_date, received_at, received_after_close)
                    VALUES
                        ({transactionId}, {paymentEvent.EventId}, {paymentEvent.PaymentId}, {payloadSha256},
                         {paymentEvent.PublicOrderNumber}, {paymentEvent.OrderType}, {paymentEvent.Currency},
                         {paymentEvent.TotalAmount}, {paymentEvent.PaymentProvider}, {occurredAt},
                         {succeededAt}, {businessDate}, {receivedAt},
                         EXISTS (SELECT 1 FROM business_day_closes WHERE business_date >= {businessDate}))
                    ON CONFLICT DO NOTHING
                    RETURNING id AS "Value"
                    """)
                .ToListAsync(cancellationToken);

            if (inserted.Count == 1)
            {
                db.SalesTransactionLines.AddRange(paymentEvent.Lines.Select(line =>
                {
                    // VAT snapshot per line; totals are only ever sums of these rounded values.
                    var vat = vatPolicy.ForLine(paymentEvent.OrderType, line.Category, line.LineTotalAmount);
                    return new SalesTransactionLine
                    {
                        Id = Guid.CreateVersion7(),
                        SalesTransactionId = transactionId,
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
                }));
                await db.SaveChangesAsync(cancellationToken);

                // Counted after the insert, so a duplicate is still answered as a duplicate when
                // the demo is full. The lock makes concurrent demo inserts count one by one.
                if (capacity is not null)
                {
                    await db.Database.ExecuteSqlAsync(
                        $"SELECT pg_advisory_xact_lock({AdvisoryLocks.DemoCapacityClass}, {AdvisoryLocks.DemoCapacityObject})",
                        cancellationToken);
                    if (await db.SalesTransactions.CountAsync(t => t.ReceivedAt >= capacity.Since, cancellationToken) > capacity.Limit)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                        return new RecordResult(RecordStatus.CapacityReached, null);
                    }
                }

                await transaction.CommitAsync(cancellationToken);
                return new RecordResult(RecordStatus.Created, transactionId);
            }
        }

        // Nothing was inserted, so the conflicting row is already committed. A fresh
        // statement (outside the finished transaction) sees it; event_id decides the answer.
        var existing = await db.SalesTransactions
            .AsNoTracking()
            .Where(t => t.EventId == paymentEvent.EventId)
            .Select(t => new { t.Id, t.PayloadSha256 })
            .SingleOrDefaultAsync(cancellationToken);

        if (existing is null)
        {
            return new RecordResult(RecordStatus.PaymentAlreadyRecorded, null);
        }

        return existing.PayloadSha256 == payloadSha256
            ? new RecordResult(RecordStatus.DuplicateEvent, existing.Id)
            : new RecordResult(RecordStatus.EventPayloadMismatch, existing.Id);
    }
}
