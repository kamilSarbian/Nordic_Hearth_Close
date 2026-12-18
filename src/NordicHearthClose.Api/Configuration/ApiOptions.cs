namespace NordicHearthClose.Api.Configuration;

/// <summary>What the public HTTP surface exposes, bound from the "Api" configuration section.</summary>
public sealed class ApiOptions
{
    public const string SectionName = "Api";

    /// <summary>
    /// Whether POST /api/business-days/{date}/close exists. Closing has no authentication, so it
    /// is off in Production; the automatic close does not depend on it.
    /// </summary>
    public bool? PublicCloseEndpointEnabled { get; set; }

    /// <summary>Exact browser origins allowed to call the API (scheme, host, optional port).</summary>
    public List<string> CorsOrigins { get; set; } = [];

    /// <summary>True for a bare http(s) origin: no wildcard, path, query or trailing slash.</summary>
    public static bool IsOrigin(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
        && !value.Contains('*')
        && uri.GetLeftPart(UriPartial.Authority) == value;
}
