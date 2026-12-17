namespace NordicHearthClose.Api.Webhooks;

/// <summary>Stable error_code values returned by the webhook endpoint.</summary>
public static class WebhookErrorCodes
{
    // 401
    public const string MissingSignatureHeaders = "missing_signature_headers";
    public const string InvalidSignatureTimestamp = "invalid_signature_timestamp";
    public const string SignatureTimestampOutOfTolerance = "signature_timestamp_out_of_tolerance";
    public const string InvalidSignature = "invalid_signature";

    // 400 / 413
    public const string MalformedJson = "malformed_json";
    public const string PayloadTooLarge = "payload_too_large";

    // 409
    public const string PaymentAlreadyRecorded = "payment_already_recorded";

    // 422
    public const string MissingField = "missing_field";
    public const string InvalidEventId = "invalid_event_id";
    public const string UnsupportedEventType = "unsupported_event_type";
    public const string InvalidTimestamp = "invalid_timestamp";
    public const string InvalidPublicOrderNumber = "invalid_public_order_number";
    public const string InvalidOrderType = "invalid_order_type";
    public const string UnsupportedCurrency = "unsupported_currency";
    public const string NoLines = "no_lines";
    public const string TooManyLines = "too_many_lines";
    public const string InvalidLinePosition = "invalid_line_position";
    public const string DuplicateLinePosition = "duplicate_line_position";
    public const string InvalidLineText = "invalid_line_text";
    public const string InvalidQuantity = "invalid_quantity";
    public const string InvalidAmount = "invalid_amount";
    public const string LineTotalMismatch = "line_total_mismatch";
    public const string OrderTotalMismatch = "order_total_mismatch";
    public const string InvalidPaymentId = "invalid_payment_id";
    public const string UnsupportedPaymentProvider = "unsupported_payment_provider";
    public const string PaymentAmountMismatch = "payment_amount_mismatch";
}
