namespace NordicHearthClose.Api.Demo;

/// <summary>
/// The last recorded demo order, in memory only (singleton, shared by all visitors), because the
/// database keeps just the hash of a body. Empty after a restart.
/// </summary>
public sealed class LastDemoOrder
{
    private volatile Entry? _entry;

    public void Set(byte[] body, DateTimeOffset instanceResetAt) => _entry = new Entry(body, instanceResetAt);

    /// <summary>The body, or null when none was sent in the instance that was reset at that time.</summary>
    public byte[]? Get(DateTimeOffset instanceResetAt) =>
        _entry is { } entry && entry.InstanceResetAt == instanceResetAt ? entry.Body : null;

    private sealed record Entry(byte[] Body, DateTimeOffset InstanceResetAt);
}
