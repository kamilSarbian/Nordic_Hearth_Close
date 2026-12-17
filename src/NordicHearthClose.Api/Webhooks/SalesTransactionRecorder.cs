using Microsoft.EntityFrameworkCore;
using NordicHearthClose.Api.Data;
using NordicHearthClose.Api.Domain;
using Npgsql;

namespace NordicHearthClose.Api.Webhooks;

public enum RecordStatus
{
    Created,
    DuplicateEvent,
    PaymentAlreadyRecorded,
}

public sealed record RecordResult(RecordStatus Status, Guid? TransactionId);

/// <summary>
/// Inserts a sales transaction and lets PostgreSQL's unique indexes decide idempotency.
/// There is deliberately no "does it exist?" query before the insert.
/// </summary>
public sealed class SalesTransactionRecorder(CloseDbContext db, TimeProvider timeProvider)
{
    public async Task<RecordResult> RecordAsync(ValidatedPaymentEvent paymentEvent, CancellationToken cancellationToken)
    {
        var transactionId = Guid.CreateVersion7();
        var transaction = new SalesTransaction
        {
            Id = transactionId,
            EventId = paymentEvent.EventId,
            PaymentId = paymentEvent.PaymentId,
            PublicOrderNumber = paymentEvent.PublicOrderNumber,
            OrderType = paymentEvent.OrderType,
            Currency = paymentEvent.Currency,
            TotalAmount = paymentEvent.TotalAmount,
            PaymentProvider = paymentEvent.PaymentProvider,
            OccurredAt = paymentEvent.OccurredAt.ToUniversalTime(),
            SucceededAt = paymentEvent.SucceededAt.ToUniversalTime(),
            BusinessDate = BusinessDate.For(paymentEvent.SucceededAt),
            ReceivedAt = timeProvider.GetUtcNow(),
            Lines = paymentEvent.Lines
                .Select(line => new SalesTransactionLine
                {
                    Id = Guid.CreateVersion7(),
                    SalesTransactionId = transactionId,
                    Position = line.Position,
                    Category = line.Category,
                    Name = line.Name,
                    Quantity = line.Quantity,
                    UnitPriceAmount = line.UnitPriceAmount,
                    LineTotalAmount = line.LineTotalAmount,
                })
                .ToList(),
        };

        db.SalesTransactions.Add(transaction);
        try
        {
            // Header and lines go in one implicit database transaction.
            await db.SaveChangesAsync(cancellationToken);
            return new RecordResult(RecordStatus.Created, transactionId);
        }
        catch (DbUpdateException exception) when (IsIdempotencyConflict(exception))
        {
            db.ChangeTracker.Clear();
        }

        // The database already rejected the insert. A concurrent duplicate may have hit
        // either unique index first, so classify by event_id: the conflicting row is
        // committed by now (PostgreSQL waits for it before raising 23505).
        var existingId = await db.SalesTransactions
            .AsNoTracking()
            .Where(t => t.EventId == paymentEvent.EventId)
            .Select(t => (Guid?)t.Id)
            .SingleOrDefaultAsync(cancellationToken);

        return existingId is not null
            ? new RecordResult(RecordStatus.DuplicateEvent, existingId)
            : new RecordResult(RecordStatus.PaymentAlreadyRecorded, null);
    }

    private static bool IsIdempotencyConflict(DbUpdateException exception) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: CloseDbContext.EventIdUniqueIndex or CloseDbContext.PaymentIdUniqueIndex,
        };
}
