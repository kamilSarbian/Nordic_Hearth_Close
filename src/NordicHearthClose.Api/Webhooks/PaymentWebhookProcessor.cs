using System.Security.Cryptography;
using System.Text.Json;
using NordicHearthClose.Api.Common;

namespace NordicHearthClose.Api.Webhooks;

/// <summary>The webhook answer. <see cref="Body"/> is serialized with the API's JSON options.</summary>
public sealed record WebhookResult(int StatusCode, object Body);

/// <summary>
/// Everything that happens to a delivery once its bytes are read: signature, contract, storage.
/// Used by the webhook endpoint and by the demo endpoints, so the demo runs the real code.
/// </summary>
public sealed class PaymentWebhookProcessor(
    WebhookSignatureVerifier verifier,
    SalesTransactionRecorder recorder,
    ILogger<PaymentWebhookProcessor> logger)
{
    /// <param name="timestamp">Value of X-NH-Timestamp.</param>
    /// <param name="signature">Value of X-NH-Signature.</param>
    /// <param name="body">The raw body bytes.</param>
    /// <param name="capacity">Demo only: the most transactions the instance may hold; null for the real webhook.</param>
    /// <param name="cancellationToken">Request cancellation.</param>
    /// <returns>The answer, or null when <paramref name="capacity"/> is reached and nothing was stored.</returns>
    public async Task<WebhookResult?> ProcessAsync(
        string? timestamp,
        string? signature,
        byte[] body,
        DemoCapacity? capacity,
        CancellationToken cancellationToken)
    {
        var signatureCheck = verifier.Verify(timestamp, signature, body);
        if (signatureCheck != SignatureCheck.Valid)
        {
            // The reason is for operators only; callers always see the same 401.
            // Never log the secret, the signature header or the body.
            logger.LogWarning("Rejected webhook signature: {SignatureFailureReason}", signatureCheck);
            return Error(StatusCodes.Status401Unauthorized, WebhookErrorCodes.InvalidSignature, "Signature verification failed.");
        }

        PaymentWebhookPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<PaymentWebhookPayload>(body, WebhookJson.Options);
        }
        catch (JsonException)
        {
            payload = null;
        }

        if (payload is null)
        {
            return Error(StatusCodes.Status400BadRequest, WebhookErrorCodes.MalformedJson, "Body must be a JSON object matching the contract.");
        }

        var (paymentEvent, validationError) = PaymentWebhookValidator.Validate(payload);
        if (paymentEvent is null)
        {
            logger.LogInformation("Webhook failed validation: {ErrorCode}", validationError!.ErrorCode);
            return new WebhookResult(StatusCodes.Status422UnprocessableEntity, validationError);
        }

        var payloadSha256 = Convert.ToHexStringLower(SHA256.HashData(body));
        var result = await recorder.RecordAsync(paymentEvent, payloadSha256, capacity, cancellationToken);
        switch (result.Status)
        {
            case RecordStatus.Created:
                logger.LogInformation(
                    "Recorded sales transaction {TransactionId} for event {EventId}",
                    result.TransactionId,
                    paymentEvent.EventId);
                return new WebhookResult(
                    StatusCodes.Status201Created,
                    new WebhookAcceptedResponse("recorded", result.TransactionId!.Value));
            case RecordStatus.DuplicateEvent:
                logger.LogInformation("Ignored duplicate event {EventId}", paymentEvent.EventId);
                return new WebhookResult(StatusCodes.Status200OK, new WebhookDuplicateResponse("duplicate_ignored"));
            case RecordStatus.EventPayloadMismatch:
                logger.LogWarning(
                    "Event {EventId} was redelivered with a different payload; nothing stored",
                    paymentEvent.EventId);
                return Error(StatusCodes.Status409Conflict, WebhookErrorCodes.EventPayloadMismatch, "This event_id is already recorded with a different payload.");
            case RecordStatus.CapacityReached:
                logger.LogInformation("Demo capacity of {Capacity} transactions reached; nothing stored", capacity!.Limit);
                return null;
            default:
                logger.LogWarning(
                    "Event {EventId} reuses payment {PaymentId} that is already recorded",
                    paymentEvent.EventId,
                    paymentEvent.PaymentId);
                return Error(StatusCodes.Status409Conflict, WebhookErrorCodes.PaymentAlreadyRecorded, "This payment_id is already recorded under another event_id.");
        }
    }

    private static WebhookResult Error(int statusCode, string code, string message) =>
        new(statusCode, new ApiError(code, message));
}
