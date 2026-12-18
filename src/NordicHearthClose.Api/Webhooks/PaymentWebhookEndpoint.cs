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
                + "Every authentication failure returns 401 invalid_signature. "
                + "Redelivering an event_id returns 200 duplicate_ignored for an identical body "
                + "and 409 event_payload_mismatch for a different one. "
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
        PaymentWebhookProcessor processor,
        CancellationToken cancellationToken)
    {
        var body = await ReadBodyAsync(request, cancellationToken);
        if (body is null)
        {
            return Results.Json(
                new ApiError(WebhookErrorCodes.PayloadTooLarge, $"Body exceeds {MaxBodyBytes} bytes."),
                statusCode: StatusCodes.Status413PayloadTooLarge);
        }

        var result = await processor.ProcessAsync(
            SingleHeader(request, WebhookSignatureVerifier.TimestampHeader),
            SingleHeader(request, WebhookSignatureVerifier.SignatureHeader),
            body,
            capacity: null,
            cancellationToken);
        return Results.Json(result!.Body, statusCode: result.StatusCode); // Null only with a capacity.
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
}
