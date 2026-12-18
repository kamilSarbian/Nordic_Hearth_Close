using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.RegularExpressions;
using NordicHearthClose.Api.Common;

namespace NordicHearthClose.Api.Webhooks;

public sealed record ValidatedLine(
    int Position,
    string Category,
    string Name,
    int Quantity,
    long UnitPriceAmount,
    long LineTotalAmount);

public sealed record ValidatedPaymentEvent(
    Guid EventId,
    DateTimeOffset OccurredAt,
    string PublicOrderNumber,
    string OrderType,
    string Currency,
    long TotalAmount,
    IReadOnlyList<ValidatedLine> Lines,
    Guid PaymentId,
    string PaymentProvider,
    DateTimeOffset SucceededAt);

/// <summary>Turns an untrusted payload into a <see cref="ValidatedPaymentEvent"/> or one <see cref="ApiError"/>.</summary>
public static partial class PaymentWebhookValidator
{
    public const string SupportedEventType = "payment.succeeded";
    public const string SupportedCurrency = "NOK";
    public const int MaxLines = 200;
    public const int MaxTextLength = 120;

    private static readonly HashSet<string> OrderTypes = new(StringComparer.Ordinal) { "dine_in", "takeaway" };
    private static readonly HashSet<string> PaymentProviders = new(StringComparer.Ordinal) { "demo", "stripe_test" };

    // Same alphabet as Nordic Hearth's orders.public_order_number check constraint.
    [GeneratedRegex("^ROA-[23456789ABCDEFGHJKLMNPQRSTUVWXYZ]{12}$", RegexOptions.CultureInvariant)]
    private static partial Regex PublicOrderNumberPattern();

    // ISO 8601 date-time with an explicit offset (Z or ±hh:mm).
    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?(Z|[+-]\d{2}:\d{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex OffsetTimestampPattern();

    public static (ValidatedPaymentEvent? Event, ApiError? Error) Validate(PaymentWebhookPayload payload)
    {
        if (!TryGuid(payload.EventId, "event_id", WebhookErrorCodes.InvalidEventId, out var eventId, out var error))
        {
            return (null, error);
        }

        if (payload.EventType is null)
        {
            return Fail(WebhookErrorCodes.MissingField, "event_type is required.", "event_type");
        }

        if (payload.EventType != SupportedEventType)
        {
            return Fail(WebhookErrorCodes.UnsupportedEventType, $"Only {SupportedEventType} is accepted.", "event_type");
        }

        if (!TryTimestamp(payload.OccurredAt, "occurred_at", out var occurredAt, out error))
        {
            return (null, error);
        }

        var order = payload.Order;
        if (order is null)
        {
            return Fail(WebhookErrorCodes.MissingField, "order is required.", "order");
        }

        if (order.PublicOrderNumber is null || !PublicOrderNumberPattern().IsMatch(order.PublicOrderNumber))
        {
            return Fail(
                WebhookErrorCodes.InvalidPublicOrderNumber,
                "public_order_number must match ROA-XXXXXXXXXXXX.",
                "order.public_order_number");
        }

        if (order.OrderType is null || !OrderTypes.Contains(order.OrderType))
        {
            return Fail(WebhookErrorCodes.InvalidOrderType, "order_type must be dine_in or takeaway.", "order.order_type");
        }

        if (order.Currency != SupportedCurrency)
        {
            return Fail(WebhookErrorCodes.UnsupportedCurrency, $"Only {SupportedCurrency} is accepted.", "order.currency");
        }

        if (order.TotalAmount is not { } totalAmount || totalAmount <= 0)
        {
            return Fail(WebhookErrorCodes.InvalidAmount, "total_amount must be a positive integer.", "order.total_amount");
        }

        if (order.Lines is null || order.Lines.Count == 0)
        {
            return Fail(WebhookErrorCodes.NoLines, "order.lines must contain at least one line.", "order.lines");
        }

        if (order.Lines.Count > MaxLines)
        {
            return Fail(WebhookErrorCodes.TooManyLines, $"order.lines may contain at most {MaxLines} lines.", "order.lines");
        }

        var lines = new List<ValidatedLine>(order.Lines.Count);
        var positions = new HashSet<int>();
        long linesSum = 0;
        for (var i = 0; i < order.Lines.Count; i++)
        {
            var field = $"order.lines[{i}]";
            var line = order.Lines[i];
            if (line is null)
            {
                return Fail(WebhookErrorCodes.MissingField, $"{field} must be an object.", field);
            }

            if (line.Position is not { } position || position < 0)
            {
                return Fail(WebhookErrorCodes.InvalidLinePosition, "position must be a non-negative integer.", $"{field}.position");
            }

            if (!positions.Add(position))
            {
                return Fail(WebhookErrorCodes.DuplicateLinePosition, "position must be unique within the order.", $"{field}.position");
            }

            if (!IsValidText(line.Category))
            {
                return Fail(WebhookErrorCodes.InvalidLineText, $"category must be 1-{MaxTextLength} characters.", $"{field}.category");
            }

            if (!PlainText.IsValid(line.Category))
            {
                return Fail(WebhookErrorCodes.InvalidCharacters, "category contains control characters or characters not allowed in XML.", $"{field}.category");
            }

            if (!IsValidText(line.Name))
            {
                return Fail(WebhookErrorCodes.InvalidLineText, $"name must be 1-{MaxTextLength} characters.", $"{field}.name");
            }

            if (!PlainText.IsValid(line.Name))
            {
                return Fail(WebhookErrorCodes.InvalidCharacters, "name contains control characters or characters not allowed in XML.", $"{field}.name");
            }

            if (line.Quantity is not { } quantity || quantity is < 1 or > 99)
            {
                return Fail(WebhookErrorCodes.InvalidQuantity, "quantity must be between 1 and 99.", $"{field}.quantity");
            }

            if (line.UnitPriceAmount is not { } unitPrice || unitPrice <= 0)
            {
                return Fail(WebhookErrorCodes.InvalidAmount, "unit_price_amount must be a positive integer.", $"{field}.unit_price_amount");
            }

            if (line.LineTotalAmount is not { } lineTotal)
            {
                return Fail(WebhookErrorCodes.MissingField, "line_total_amount is required.", $"{field}.line_total_amount");
            }

            long expectedLineTotal;
            try
            {
                expectedLineTotal = checked(unitPrice * quantity);
                linesSum = checked(linesSum + lineTotal);
            }
            catch (OverflowException)
            {
                return Fail(WebhookErrorCodes.InvalidAmount, "Amounts are out of range.", field);
            }

            if (lineTotal != expectedLineTotal)
            {
                return Fail(
                    WebhookErrorCodes.LineTotalMismatch,
                    "line_total_amount must equal unit_price_amount * quantity.",
                    $"{field}.line_total_amount");
            }

            lines.Add(new ValidatedLine(position, line.Category!.Trim(), line.Name!.Trim(), quantity, unitPrice, lineTotal));
        }

        if (linesSum != totalAmount)
        {
            return Fail(WebhookErrorCodes.OrderTotalMismatch, "The sum of line totals must equal total_amount.", "order.total_amount");
        }

        var payment = payload.Payment;
        if (payment is null)
        {
            return Fail(WebhookErrorCodes.MissingField, "payment is required.", "payment");
        }

        if (!TryGuid(payment.PaymentId, "payment.payment_id", WebhookErrorCodes.InvalidPaymentId, out var paymentId, out error))
        {
            return (null, error);
        }

        if (payment.Provider is null || !PaymentProviders.Contains(payment.Provider))
        {
            return Fail(WebhookErrorCodes.UnsupportedPaymentProvider, "provider must be demo or stripe_test.", "payment.provider");
        }

        if (payment.Amount is not { } paymentAmount)
        {
            return Fail(WebhookErrorCodes.MissingField, "payment.amount is required.", "payment.amount");
        }

        if (paymentAmount != totalAmount)
        {
            return Fail(WebhookErrorCodes.PaymentAmountMismatch, "payment.amount must equal order.total_amount.", "payment.amount");
        }

        if (!TryTimestamp(payment.SucceededAt, "payment.succeeded_at", out var succeededAt, out error))
        {
            return (null, error);
        }

        var validated = new ValidatedPaymentEvent(
            eventId,
            occurredAt,
            order.PublicOrderNumber,
            order.OrderType,
            order.Currency,
            totalAmount,
            lines,
            paymentId,
            payment.Provider,
            succeededAt);
        return (validated, null);
    }

    private static (ValidatedPaymentEvent?, ApiError?) Fail(string code, string message, string field) =>
        (null, new ApiError(code, message, field));

    private static bool IsValidText([NotNullWhen(true)] string? value) =>
        value is not null && value.Trim().Length is > 0 and <= MaxTextLength;

    private static bool TryGuid(string? value, string field, string invalidCode, out Guid result, out ApiError? error)
    {
        result = Guid.Empty;
        if (value is null)
        {
            error = new ApiError(WebhookErrorCodes.MissingField, $"{field} is required.", field);
            return false;
        }

        if (!Guid.TryParseExact(value, "D", out result) || result == Guid.Empty)
        {
            error = new ApiError(invalidCode, $"{field} must be a UUID.", field);
            return false;
        }

        error = null;
        return true;
    }

    private static bool TryTimestamp(string? value, string field, out DateTimeOffset result, out ApiError? error)
    {
        result = default;
        if (value is null)
        {
            error = new ApiError(WebhookErrorCodes.MissingField, $"{field} is required.", field);
            return false;
        }

        if (!OffsetTimestampPattern().IsMatch(value)
            || !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out result))
        {
            error = new ApiError(
                WebhookErrorCodes.InvalidTimestamp,
                $"{field} must be an ISO 8601 date-time with an offset.",
                field);
            return false;
        }

        error = null;
        return true;
    }
}
