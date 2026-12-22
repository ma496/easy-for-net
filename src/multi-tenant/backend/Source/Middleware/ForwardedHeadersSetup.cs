using Microsoft.AspNetCore.HttpOverrides;

namespace Backend.Middleware;

/// <summary>
/// Decides which proxies' <c>X-Forwarded-*</c> headers the API believes, and so which address a request
/// is said to come from - the address the rate limiter counts it against.
/// </summary>
/// <remarks>
/// <para>
/// Without <c>ForwardedHeaders:TrustPrivateNetworks</c> only a loopback proxy is trusted, and only for
/// one hop: the framework's defaults, right for a proxy on the same machine and for running locally.
/// </para>
/// <para>
/// With it, every proxy on a private network is trusted and <c>X-Forwarded-For</c> is walked back
/// past all of them. Behind Coolify a request reaches the API through two proxies - Traefik, then
/// Caddy - both on Docker's private network, and Caddy appends Traefik's address to the header the
/// browser's address is already in. Walking back stops at the first public address, which is the
/// visitor's: an entry a client wrote into the header itself sits to the left of that and is never
/// reached. It is for a deployment whose API port is reachable only through those proxies - never one
/// exposed directly, where any container or host on a private network could claim any address.
/// </para>
/// </remarks>
static class ForwardedHeadersSetup
{
    /// <summary>
    /// The configuration key that turns on trust in proxies on private networks.
    /// </summary>
    public const string TrustPrivateNetworksKey = "ForwardedHeaders:TrustPrivateNetworks";

    /// <summary>
    /// The private, loopback and link-local ranges a proxy in the deployment's own network may sit in.
    /// An IPv4 address reaching the API in its IPv6-mapped form (<c>::ffff:10.0.0.5</c>) is matched
    /// against the IPv4 ranges by the middleware itself, which maps it back first, so no mapped range is
    /// listed.
    /// </summary>
    public static readonly IReadOnlyList<System.Net.IPNetwork> PrivateNetworks =
    [
        System.Net.IPNetwork.Parse("10.0.0.0/8"),
        System.Net.IPNetwork.Parse("172.16.0.0/12"),
        System.Net.IPNetwork.Parse("192.168.0.0/16"),
        System.Net.IPNetwork.Parse("127.0.0.0/8"),
        System.Net.IPNetwork.Parse("::1/128"),
        System.Net.IPNetwork.Parse("fc00::/7"),
        System.Net.IPNetwork.Parse("fe80::/10"),
    ];

    /// <summary>
    /// Applies the headers the API reads and the proxies it trusts to <paramref name="options"/>.
    /// </summary>
    /// <param name="options">The forwarded-headers options to configure.</param>
    /// <param name="trustPrivateNetworks">Whether every proxy on a private network is trusted.</param>
    public static void Configure(ForwardedHeadersOptions options, bool trustPrivateNetworks)
    {
        // X-Forwarded-Host too: the host a request arrived on names the tenant (or the platform) it is for,
        // and behind a proxy that is the host the browser asked for, not the proxy's upstream address.
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
        if (!trustPrivateNetworks)
        {
            return;
        }

        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        foreach (var network in PrivateNetworks)
        {
            options.KnownIPNetworks.Add(network);
        }

        // no limit: walk back past every trusted hop, however many stand between the visitor and the API
        options.ForwardLimit = null;
    }
}
