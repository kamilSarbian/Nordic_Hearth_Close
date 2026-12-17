using System.Text.Json;
using NordicHearthClose.Api.Common;

namespace NordicHearthClose.Api.Webhooks;

public sealed record WebhookAcceptedResponse(string Status, Guid TransactionId);

public sealed record WebhookDuplicateResponse(string Status);

public static class PaymentWebhookEndpoint
{
    public const string Route = "/webhooks/nordic-hearth/payments";
    public const int MaxBodyBytes = 256 * 1024;

    public static IEndpointRouteBuilder MapPaymentWebhook(this IEndpointRouteBuilder app)
    {
        app.MapPost(Route, HandleAsync)
            .WithName("ReceiveNordicHearthPayment")
            .WithTags("Webhooks")
            .WithSummary("Receive a signed payment.succeeded event from Nordic Hearth.")
            .WithDescription(
                "Headers: X-NH-Timestamp (unix seconds) and X-NH-Signature "
                + "(sha256=<hex HMAC-SHA256(secret, timestamp + \".\" + raw body)>). "
                + "Timestamps more than 300 seconds from server time are rejected. "
                + "Amounts are integers in øre.")
            .Accepts<PaymentWebhookPayload>("application/json")
            .Produces<WebhookAcceptedResponse>(StatusCodes.Status201Created)
            .Produces<WebhookDuplicateResponse>(StatusCodes.Status200OK)
            .Produces<ApiError>(StatusCodes.Status400BadRequest)
            .Produces<ApiError>(StatusCodes.Status401Unauthorized)
            .Produces<ApiError>(StatusCodes.Status409Conflict)
            .Produces<ApiError>(StatusCodes.Status413PayloadTooLarge)
            .Produces<ApiError>(StatusCodes.Status422UnprocessableEntity);
        return app;
    }

    private static async Task<IResult> HandleAsync(
        HttpRequest request,
        WebhookSignatureVerifier verifier,
        SalesTransactionRecorder recorder,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var logger = loggerFactory.CreateLogger(typeof(PaymentWebhookEndpoint));

        var body = await ReadBodyAsync(request, cancellationToken);
        if (body is null)
        {
            return Error(StatusCodes.Status413PayloadTooLarge, WebhookErrorCodes.PayloadTooLarge, $"Body exceeds {MaxBodyBytes} bytes.");
        }

        var signatureCheck = verifier.Verify(
            SingleHeader(request, WebhookSignatureVerifier.TimestampHeader),
            SingleHeader(request, WebhookSignatureVerifier.SignatureHeader),
            body);
        if (signatureCheck != SignatureCheck.Valid)
        {
            logger.LogWarning("Rejected webhook: {SignatureCheck}", signatureCheck);
            return signatureCheck switch
            {
                SignatureCheck.MissingHeaders => Unauthorized(WebhookErrorCodes.MissingSignatureHeaders, "Signature headers are required."),
                SignatureCheck.InvalidTimestamp => Unauthorized(WebhookErrorCodes.InvalidSignatureTimestamp, "X-NH-Timestamp must be unix seconds."),
                SignatureCheck.TimestampOutOfTolerance => Unauthorized(WebhookErrorCodes.SignatureTimestampOutOfTolerance, "X-NH-Timestamp is outside the allowed window."),
                _ => Unauthorized(WebhookErrorCodes.InvalidSignature, "Signature is invalid."),
            };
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
            return Results.Json(validationError, statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        var result = await recorder.RecordAsync(paymentEvent, cancellationToken);
        switch (result.Status)
        {
            case RecordStatus.Created:
                logger.LogInformation(
                    "Recorded sales transaction {TransactionId} for event {EventId}",
                    result.TransactionId,
                    paymentEvent.EventId);
                return Results.Json(
                    new WebhookAcceptedResponse("recorded", result.TransactionId!.Value),
                    statusCode: StatusCodes.Status201Created);
            case RecordStatus.DuplicateEvent:
                logger.LogInformation("Ignored duplicate event {EventId}", paymentEvent.EventId);
                return Results.Json(new WebhookDuplicateResponse("duplicate_ignored"), statusCode: StatusCodes.Status200OK);
            default:
                logger.LogWarning(
                    "Event {EventId} reuses payment {PaymentId} that is already recorded",
                    paymentEvent.EventId,
                    paymentEvent.PaymentId);
                return Error(StatusCodes.Status409Conflict, WebhookErrorCodes.PaymentAlreadyRecorded, "This payment_id is already recorded under another event_id.");
        }
    }

    private static string? SingleHeader(HttpRequest request, string name)
    {
        var values = request.Headers[name];
        return values.Count == 1 ? values[0] : null;
    }

    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (request.ContentLength > MaxBodyBytes)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static IResult Unauthorized(string code, string message) =>
        Error(StatusCodes.Status401Unauthorized, code, message);

    private static IResult Error(int statusCode, string code, string message) =>
        Results.Json(new ApiError(code, message), statusCode: statusCode);
}
