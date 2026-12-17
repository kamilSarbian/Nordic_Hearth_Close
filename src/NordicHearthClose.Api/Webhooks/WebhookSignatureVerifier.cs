using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using NordicHearthClose.Api.Configuration;

namespace NordicHearthClose.Api.Webhooks;

public enum SignatureCheck
{
    Valid,
    MissingHeaders,
    InvalidTimestamp,
    TimestampOutOfTolerance,
    InvalidSignature,
}

/// <summary>
/// Verifies X-NH-Signature: sha256=hex(HMAC-SHA256(secret, timestamp + "." + raw body)).
/// </summary>
public sealed class WebhookSignatureVerifier(IOptions<WebhookOptions> options, TimeProvider timeProvider)
{
    public const string TimestampHeader = "X-NH-Timestamp";
    public const string SignatureHeader = "X-NH-Signature";
    private const string SignaturePrefix = "sha256=";
    private const int Sha256HexLength = 64;

    public SignatureCheck Verify(string? timestamp, string? signature, ReadOnlySpan<byte> rawBody)
    {
        if (string.IsNullOrEmpty(timestamp) || string.IsNullOrEmpty(signature))
        {
            return SignatureCheck.MissingHeaders;
        }

        // NumberStyles.None: digits only, so the signed string is exactly what was parsed.
        if (!long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var unixSeconds))
        {
            return SignatureCheck.InvalidTimestamp;
        }

        var now = timeProvider.GetUtcNow().ToUnixTimeSeconds();
        if (Math.Abs(now - unixSeconds) > WebhookOptions.TimestampToleranceSeconds)
        {
            return SignatureCheck.TimestampOutOfTolerance;
        }

        if (signature.Length != SignaturePrefix.Length + Sha256HexLength
            || !signature.StartsWith(SignaturePrefix, StringComparison.Ordinal))
        {
            return SignatureCheck.InvalidSignature;
        }

        byte[] provided;
        try
        {
            provided = Convert.FromHexString(signature.AsSpan(SignaturePrefix.Length));
        }
        catch (FormatException)
        {
            return SignatureCheck.InvalidSignature;
        }

        var expected = ComputeSignature(options.Value.Secret, timestamp, rawBody);
        return CryptographicOperations.FixedTimeEquals(expected, provided)
            ? SignatureCheck.Valid
            : SignatureCheck.InvalidSignature;
    }

    /// <summary>Raw HMAC-SHA256 bytes over <c>timestamp + "." + body</c>.</summary>
    public static byte[] ComputeSignature(string secret, string timestamp, ReadOnlySpan<byte> rawBody)
    {
        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(secret));
        hmac.AppendData(Encoding.ASCII.GetBytes(timestamp + "."));
        hmac.AppendData(rawBody);
        return hmac.GetHashAndReset();
    }
}
