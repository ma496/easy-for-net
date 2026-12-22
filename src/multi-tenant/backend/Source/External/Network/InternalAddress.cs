using System.Net;
using System.Net.Sockets;

namespace Backend.External.Network;

/// <summary>
/// Tells an address or a host name that reaches inside the deployment - loopback, private, link-local
/// (the cloud metadata address among them), carrier-grade NAT, unspecified, multicast or reserved - from
/// one on the public internet. What a value a tenant administrator chooses (a mail server, a webhook)
/// is held to before the server connects to it.
/// </summary>
/// <remarks>
/// The documentation ranges (<c>192.0.2.0/24</c>, <c>198.51.100.0/24</c>, <c>203.0.113.0/24</c>,
/// <c>2001:db8::/32</c>) are not internal: nothing routes them, so they reach no internal service either.
/// An IPv6 address carrying an IPv4 one - mapped (<c>::ffff:a.b.c.d</c>), compatible (<c>::a.b.c.d</c>),
/// NAT64 (<c>64:ff9b::/96</c>) or 6to4 (<c>2002::/16</c>) - is judged by the IPv4 address it carries.
/// </remarks>
public static class InternalAddress
{
    /// <summary>
    /// Name suffixes that never name a public host: <c>localhost</c> (RFC 6761), mDNS's <c>local</c>,
    /// <c>internal</c> (cloud metadata and private zones) and <c>home.arpa</c> (RFC 8375).
    /// </summary>
    private static readonly string[] ReservedSuffixes = [".localhost", ".local", ".internal", ".home.arpa"];

    /// <summary>The IPv4 ranges that reach inside a deployment, or nowhere, as (network, prefix length).</summary>
    private static readonly (uint Network, int PrefixLength)[] InternalIPv4Ranges =
    [
        (Ipv4(0, 0, 0, 0), 8),        // "this network", 0.0.0.0 included
        (Ipv4(10, 0, 0, 0), 8),       // RFC 1918
        (Ipv4(100, 64, 0, 0), 10),    // carrier-grade NAT, RFC 6598
        (Ipv4(127, 0, 0, 0), 8),      // loopback
        (Ipv4(169, 254, 0, 0), 16),   // link-local, the cloud metadata address 169.254.169.254 included
        (Ipv4(172, 16, 0, 0), 12),    // RFC 1918
        (Ipv4(192, 0, 0, 0), 24),     // IETF protocol assignments
        (Ipv4(192, 168, 0, 0), 16),   // RFC 1918
        (Ipv4(198, 18, 0, 0), 15),    // benchmarking
        (Ipv4(224, 0, 0, 0), 4),      // multicast
        (Ipv4(240, 0, 0, 0), 4),      // reserved, the limited broadcast address included
    ];

    /// <summary>Whether <paramref name="address"/> is loopback, private, link-local, unspecified or otherwise not a public unicast address.</summary>
    public static bool IsInternal(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            var value = Ipv4(bytes[0], bytes[1], bytes[2], bytes[3]);
            return InternalIPv4Ranges.Any(range => InRange(value, range.Network, range.PrefixLength));
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return true;
        }

        if (address.IsIPv4MappedToIPv6)
        {
            return IsInternal(address.MapToIPv4());
        }

        var v6 = address.GetAddressBytes();
        if (address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6Loopback)
            || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal || address.IsIPv6Multicast)
        {
            return true;
        }

        // ::a.b.c.d (IPv4-compatible, deprecated) and 64:ff9b::a.b.c.d (NAT64) carry an IPv4 address in their last 32 bits.
        if (v6.Take(12).All(b => b == 0) || HasPrefix(v6, [0x00, 0x64, 0xff, 0x9b, 0, 0, 0, 0, 0, 0, 0, 0]))
        {
            return IsInternal(new IPAddress(v6[12..16]));
        }

        // 2002:aabb:ccdd::/48 (6to4) carries a.b.c.d in bits 16-47.
        if (v6[0] == 0x20 && v6[1] == 0x02)
        {
            return IsInternal(new IPAddress(v6[2..6]));
        }

        // 100::/64 is the discard-only prefix.
        return HasPrefix(v6, [0x01, 0x00, 0, 0, 0, 0, 0, 0]);
    }

    /// <summary>
    /// Whether <paramref name="host"/> is internal on its face, with no lookup: an internal IP literal
    /// (brackets allowed), a single-label name (<c>localhost</c>, <c>redis</c>, <c>postgres</c> - what a
    /// container network or a search domain answers) or a name under a reserved suffix
    /// (<c>*.localhost</c>, <c>*.local</c>, <c>*.internal</c>, <c>*.home.arpa</c>). A trailing dot is ignored.
    /// </summary>
    /// <param name="host">The host as an administrator wrote it.</param>
    /// <param name="literal">The IP address <paramref name="host"/> spells, when it is a literal.</param>
    public static bool IsInternalHostName(string host, out IPAddress? literal)
    {
        var name = Normalize(host);
        if (IPAddress.TryParse(name, out literal))
        {
            return IsInternal(literal);
        }

        literal = null;
        if (name.Length == 0 || !name.Contains('.'))
        {
            return true;
        }

        return ReservedSuffixes.Any(suffix => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The host trimmed, without the brackets of an IPv6 literal and without a trailing dot.</summary>
    public static string Normalize(string host)
    {
        var name = host.Trim();
        if (name.Length > 1 && name[0] == '[' && name[^1] == ']')
        {
            name = name[1..^1];
        }

        return name.TrimEnd('.');
    }

    private static uint Ipv4(byte a, byte b, byte c, byte d) => ((uint)a << 24) | ((uint)b << 16) | ((uint)c << 8) | d;

    private static bool InRange(uint value, uint network, int prefixLength)
    {
        var mask = prefixLength == 0 ? 0u : uint.MaxValue << (32 - prefixLength);
        return (value & mask) == (network & mask);
    }

    private static bool HasPrefix(byte[] bytes, byte[] prefix) => bytes.AsSpan().StartsWith(prefix);
}
