namespace NordicHearthClose.Api.Configuration;

/// <summary>PostgreSQL connection settings, read from ConnectionStrings:Default.</summary>
public sealed class DatabaseOptions
{
    public const string ConnectionStringName = "Default";

    public string ConnectionString { get; set; } = string.Empty;
}
