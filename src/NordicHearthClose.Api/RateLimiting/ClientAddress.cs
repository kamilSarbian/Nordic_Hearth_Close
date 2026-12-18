using System.Net;
using System.Net.Sockets;

namespace NordicHearthClose.Api.RateLimiting;

/// <summary>
/// The key of the per-client limits. NOT TRUSTED: Render's documentation does not describe client
/// addresses. Render staff say the first X-Forwarded-For entry is the client
/// (feedback.render.com, "Send the correct X-Forwarded-For", 2021), and a user there reports that
/// a value sent by the client is kept, so anyone can choose it. It is good enough to keep
/// visitors apart; only the global limits protect the service.
/// </summary>
public static class ClientAddress
{
    public const string Header = "X-Forwarded-For";

    public static string KeyFor(HttpContext context)
    {
        var forwarded = context.Request.Headers[Header];
        var first = forwarded.Count > 0 ? forwarded[0].AsSpan() : default;
        var comma = first.IndexOf(',');
        if (comma >= 0)
        {
            first = first[..comma];
        }

        var address = IPAddress.TryParse(first.Trim(), out var parsed) ? parsed : context.Connection.RemoteIpAddress;
        return address is null ? "unknown" : Normalize(address);
    }

    /// <summary>One IPv6 customer usually holds a whole /64, so the key is the network.</summary>
    private static string Normalize(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        return address.AddressFamily == AddressFamily.InterNetworkV6
            ? Convert.ToHexStringLower(address.GetAddressBytes().AsSpan(0, 8))
            : address.ToString();
    }
}
