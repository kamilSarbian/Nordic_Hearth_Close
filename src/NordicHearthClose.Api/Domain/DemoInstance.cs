namespace NordicHearthClose.Api.Domain;

/// <summary>
/// The single row that says when the public demo was last recreated. Written only by the
/// database function reset_demo_instance.
/// </summary>
public sealed class DemoInstance
{
    public short Id { get; set; }

    public DateTimeOffset LastResetAt { get; set; }
}
