#nullable enable
using Elf.Shared;
using System.Net;
using System.Net.Sockets;

namespace Elf.App.Auth;

public class OidcPublicEndpoints
{
    // Special-purpose ranges not covered by the forwarder's private-address check.
    private static readonly IPNetwork[] Reserved =
    [
        IPNetwork.Parse("192.0.0.0/24"), IPNetwork.Parse("192.0.2.0/24"),
        IPNetwork.Parse("192.88.99.0/24"), IPNetwork.Parse("198.51.100.0/24"),
        IPNetwork.Parse("203.0.113.0/24"), IPNetwork.Parse("2001::/23"),
        IPNetwork.Parse("2001:db8::/32"), IPNetwork.Parse("2002::/16"), IPNetwork.Parse("3fff::/20")
    ];

    internal static bool IsPublicHttpsUri(Uri? uri)
    {
        if (uri is not { IsAbsoluteUri: true, IsLoopback: false } ||
            uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
        {
            return false;
        }

        return uri.HostNameType == UriHostNameType.Dns
            ? uri.IdnHost.TrimEnd('.').Contains('.')
            : IPAddress.TryParse(uri.IdnHost, out var address) && IsPublicAddress(address);
    }

    internal static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (Utils.IsPrivateIP(address) || Reserved.Any(range => range.Contains(address))) return false;

        return address.AddressFamily == AddressFamily.InterNetwork ||
            (address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId == 0 &&
                (address.GetAddressBytes()[0] & 0xe0) == 0x20);
    }

    public virtual async Task ValidateAuthorizationAsync(string endpoint, CancellationToken ct)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || !IsPublicHttpsUri(uri))
            throw new HttpRequestException("The provider authorization endpoint must use public HTTPS.");

        await ResolvePublicAddressesAsync(uri.IdnHost, ct);
    }

    internal static async Task<IPAddress[]> ResolvePublicAddressesAsync(string host, CancellationToken ct)
    {
        var addresses = await Dns.GetHostAddressesAsync(host, ct);
        if (addresses.Length == 0 || addresses.Any(address => !IsPublicAddress(address)))
            throw new HttpRequestException("OIDC endpoints must resolve only to public addresses.");

        return addresses;
    }
}

internal sealed class OidcPublicBackchannel() : DelegatingHandler(new SocketsHttpHandler
{
    AllowAutoRedirect = false,
    UseCookies = false,
    UseProxy = false,
    ConnectTimeout = TimeSpan.FromSeconds(10),
    ConnectCallback = ConnectAsync
})
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (!OidcPublicEndpoints.IsPublicHttpsUri(request.RequestUri))
            throw new HttpRequestException("OIDC endpoints must use public HTTPS.");

        return base.SendAsync(request, ct);
    }

    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        // Connect directly to the addresses just validated for this request.
        var addresses = await OidcPublicEndpoints.ResolvePublicAddressesAsync(context.DnsEndPoint.Host, ct);
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
