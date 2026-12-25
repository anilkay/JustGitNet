using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Options;

namespace JustGitNet.Outside;

/// <summary>Why another server is not called. The message is shown to the user.</summary>
public sealed class OutsideException(string message) : Exception(message);

/// <summary>
/// Decides which other servers this one may call. Users type the addresses, and the server stands where they do not: next to
/// databases, routers and the services of a cloud. So private addresses are closed until an admin opens their network in the settings.
/// </summary>
public sealed class OutsideGuard(IOptions<AppOptions> options)
{
    public const int MaxLength = 500;

    // Not reachable from the internet, or a way around this list.
    private static readonly IPNetwork[] Special =
    [
        .. new[]
        {
            "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12", "192.0.0.0/24", "192.0.2.0/24",
            "192.88.99.0/24", "192.168.0.0/16", "198.18.0.0/15", "198.51.100.0/24", "203.0.113.0/24", "224.0.0.0/3",
            "2001::/23", "2001:db8::/32", "2002::/16", "3fff::/20",
        }.Select(IPNetwork.Parse),
    ];

    private static readonly IPNetwork PublicV6 = IPNetwork.Parse("2000::/3");

    private readonly IPNetwork[] _allowed = [.. options.Value.AllowedPrivateNetworks.Select(IPNetwork.Parse)];

    /// <summary>Reads what a user typed. Whether the server may go there is decided when it does.</summary>
    public static (Uri? Address, string? Error) Parse(string? text)
    {
        text = text?.Trim() ?? "";
        if (text.Length > MaxLength || text.Any(char.IsControl) || !Uri.TryCreate(text, UriKind.Absolute, out var address)
            || address.Scheme is not ("https" or "http") || address.Host.Length == 0)
        {
            return (null, "Adres https:// ile başlayan tam bir adres olmalı.");
        }

        return address.UserInfo.Length > 0 ? (null, "Adresin içine kullanıcı adı ya da şifre yazmayın.") : (address, null);
    }

    /// <summary>The address to connect to. The caller must use this one: asked again, the name could lead elsewhere.</summary>
    public async Task<IPAddress> ResolveAsync(string scheme, string host, CancellationToken ct = default)
    {
        IPAddress[] found;
        try
        {
            found = IPAddress.TryParse(host, out var number) ? [number] : await Dns.GetHostAddressesAsync(host, ct);
        }
        catch (Exception error) when (error is SocketException or ArgumentException)
        {
            throw new OutsideException($"{host} bulunamadı.");
        }

        // IPv4 first: many networks have no way out for the other.
        var addresses = found.Select(a => a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a).OrderBy(a => a.AddressFamily == AddressFamily.InterNetworkV6).ToList();
        if (addresses.FirstOrDefault(a => _allowed.Any(network => network.Contains(a))) is { } opened)
        {
            return opened;
        }

        if (addresses.FirstOrDefault(IsPublic) is not { } address)
        {
            throw new OutsideException(addresses.Count == 0
                ? $"{host} bulunamadı."
                : $"{host} özel bir ağda. Sunucunun oraya bağlanabilmesi için yönetici bu ağı AllowedPrivateNetworks ayarına eklemeli.");
        }

        return scheme == Uri.UriSchemeHttps ? address : throw new OutsideException("İnternetteki adresler https:// ile başlamalı.");
    }

    public static bool IsPublic(IPAddress address) =>
        !Special.Any(network => network.Contains(address)) && (address.AddressFamily == AddressFamily.InterNetwork || PublicV6.Contains(address));

    /// <summary>For requests to addresses that users typed: every connection is checked, and nothing leads on to another place.</summary>
    public SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(1),
        ConnectCallback = async (context, ct) =>
        {
            var address = await ResolveAsync(context.InitialRequestMessage.RequestUri!.Scheme, context.DnsEndPoint.Host, ct);
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(address, context.DnsEndPoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    };
}
