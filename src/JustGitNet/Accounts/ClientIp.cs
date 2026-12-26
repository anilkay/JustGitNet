using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Options;

namespace JustGitNet.Accounts;

/// <summary>Networks a reverse proxy may connect from. Only connections from here may name another address.</summary>
public sealed class TrustedNetworks(IOptions<AppOptions> options, ILogger<TrustedNetworks> logger)
{
    // Not the private networks: on those are colleagues too, who could name another address for each attempt to log in.
    private static readonly string[] Defaults = ["127.0.0.0/8", "::1/128"];

    private const int MaxNotices = 10;

    private readonly ConcurrentDictionary<IPAddress, bool> _noticed = [];

    public IReadOnlyList<IPNetwork> All { get; } =
        (options.Value.TrustedProxyNetworks is { Length: > 0 } configured ? configured : Defaults)
        .Select(IPNetwork.Parse)
        .ToArray();

    public bool Contains(IPAddress address) => All.Any(network => network.Contains(address));

    /// <summary>Tells the log once about each proxy that nobody has named in the settings. Call it before the headers are applied.</summary>
    public void Notice(HttpContext context)
    {
        if (context.Connection.RemoteIpAddress is { } connection && ClientIp.Unmap(connection) is var address
            && (context.Request.Headers.ContainsKey("X-Forwarded-For") || context.Request.Headers.ContainsKey(ClientIp.CloudflareHeader))
            && !Contains(address) && _noticed.Count < MaxNotices && _noticed.TryAdd(address, true))
        {
            logger.LogWarning(
                "{Address} sends the headers of a reverse proxy, but is not in TrustedProxyNetworks, so they are ignored: all visitors behind it count as one, and links and cookies are those of plain HTTP. "
                + "If it is your proxy, set JustGitNet__TrustedProxyNetworks__0 to its network", address);
        }
    }
}

public static class ClientIp
{
    public const string CloudflareHeader = "CF-Connecting-IP";

    // UseForwardedHeaders leaves the replaced address here.
    private const string OriginalForHeader = "X-Original-For";

    /// <summary>
    /// The visitor's address as the login limit should see it. UseForwardedHeaders has already applied
    /// X-Forwarded-For. Cloudflare's own header counts only without it: after it the address is the visitor's,
    /// and a visitor on a private network must not be able to pick another one.
    /// An IPv6 visitor usually controls a whole /64, so those addresses count as one.
    /// </summary>
    public static IPAddress? Of(HttpContext context)
    {
        if (context.Connection.RemoteIpAddress is not { } connection)
        {
            return null;
        }

        var address = Unmap(connection);
        if (!context.Request.Headers.ContainsKey(OriginalForHeader)
            && context.RequestServices.GetRequiredService<TrustedNetworks>().Contains(address)
            && IPAddress.TryParse(context.Request.Headers[CloudflareHeader].ToString(), out var visitor))
        {
            address = Unmap(visitor);
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address;
        }

        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes);
    }

    public static IPAddress Unmap(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}
