using System.Net;
using System.Net.Sockets;
using System.Security.Claims;

namespace Backend.Middleware;

/// <summary>
/// Names the bucket a rate limiter counts a request in: the signed-in account, else the address the
/// request came from - or, for a policy counted per address whoever is signed in, the address alone.
/// </summary>
/// <remarks>
/// <para>
/// The two kinds of key carry different prefixes - <c>u:</c> and <c>ip:</c> - so an account id can
/// never be the same text as an address and share its bucket. The address is the one
/// <see cref="ForwardedHeadersSetup"/> lets the forwarded-headers middleware settle on, so behind
/// trusted proxies it is the visitor's own, not the last proxy's.
/// </para>
/// <para>
/// An IPv6 address is counted by its <c>/64</c> prefix (<c>ip:2001:db8:1:2::/64</c>), not the whole
/// address: a single subscriber is routinely handed a whole <c>/64</c>, so keying on the full address
/// would let one visitor rotate through billions of addresses, each with fresh buckets. An IPv4
/// address, and an IPv4 address mapped into IPv6, is counted by the IPv4 address itself.
/// </para>
/// </remarks>
static class RateLimitPartitionKey
{
    /// <summary>
    /// The partition key for <paramref name="context"/>.
    /// </summary>
    /// <param name="context">The request being counted.</param>
    /// <returns><c>u:&lt;userId&gt;</c> for a signed-in caller, otherwise the address key
    /// <see cref="ForAddress"/> returns.</returns>
    public static string For(HttpContext context)
    {
        var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!string.IsNullOrEmpty(userId))
        {
            return $"u:{userId}";
        }

        return ForAddress(context);
    }

    /// <summary>
    /// The partition key naming the address <paramref name="context"/> came from, whether or not the
    /// caller is signed in - for a limit on what one address may try (sign-in, mail).
    /// </summary>
    /// <param name="context">The request being counted.</param>
    /// <returns><c>ip:&lt;IPv4 address&gt;</c> or <c>ip:&lt;IPv6 prefix&gt;/64</c> (<c>ip:unknown</c> when
    /// the connection has no address).</returns>
    public static string ForAddress(HttpContext context)
        => $"ip:{AddressKey(context.Connection.RemoteIpAddress)}";

    /// <summary>
    /// The part of an address a limit counts by: an IPv4 address (an IPv4-mapped IPv6 one mapped back)
    /// as written, an IPv6 address as its <c>/64</c> prefix.
    /// </summary>
    /// <param name="address">The address, or <see langword="null"/> when the connection has none.</param>
    /// <returns>The text the key is built from.</returns>
    public static string AddressKey(IPAddress? address)
    {
        if (address is null)
        {
            return "unknown";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return $"{new IPAddress(bytes)}/64";
    }
}
