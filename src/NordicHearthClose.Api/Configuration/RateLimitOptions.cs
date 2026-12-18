namespace NordicHearthClose.Api.Configuration;

/// <summary>Requests per minute for one client address and for everyone together.</summary>
public sealed class RateLimit
{
    public int PerClient { get; set; }

    public int Global { get; set; }
}

/// <summary>Request limits per group of endpoints, bound from the "RateLimits" configuration section.</summary>
public sealed class RateLimitOptions
{
    public const string SectionName = "RateLimits";

    /// <summary>send-order, resend and send-bad-signature together.</summary>
    public RateLimit Demo { get; set; } = new();

    public RateLimit Close { get; set; } = new();

    public RateLimit Export { get; set; } = new();

    public RateLimit Read { get; set; } = new();

    public IEnumerable<RateLimit> All => [Demo, Close, Export, Read];
}
