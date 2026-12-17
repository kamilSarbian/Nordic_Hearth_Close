namespace NordicHearthClose.Api.Configuration;

/// <summary>Shared secret and replay window for inbound Nordic Hearth webhooks.</summary>
public sealed class WebhookOptions
{
    /// <summary>Configuration key (also the environment variable name) holding the secret.</summary>
    public const string SecretKey = "WEBHOOK_SECRET";

    public const int MinimumSecretLength = 32;

    /// <summary>Maximum allowed distance between the signed timestamp and server time.</summary>
    public const int TimestampToleranceSeconds = 300;

    public string Secret { get; set; } = string.Empty;
}
