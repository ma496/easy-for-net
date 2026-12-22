using System.Net;
using System.Security.Claims;
using Backend.Middleware;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Backend.Tests.Middleware;

/// <summary>
/// Tests which bucket the global rate limiter counts a request in, after the forwarded-headers
/// middleware has settled on the address the request came from.
/// </summary>
/// <remarks>
/// The deployment these model is Coolify's: the browser reaches Traefik, Traefik reaches Caddy and Caddy
/// reaches the API, every proxy on Docker's private network, and Caddy appends Traefik's address to the
/// <c>X-Forwarded-For</c> the visitor's address is already in.
/// </remarks>
public class RateLimitPartitionKeyTests
{
    private const string Caddy = "172.18.0.6";
    private const string Traefik = "172.18.0.5";
    private const string Visitor = "203.0.113.7";

    /// <summary>
    /// Verifies that a request through two trusted private proxies is keyed on the public client
    /// address the first proxy recorded.
    /// </summary>
    [Fact]
    public async Task Keys_On_The_Visitor_Behind_Two_Private_Proxies()
    {
        var context = await ForwardAsync(trustPrivateNetworks: true, Caddy, $"{Visitor}, {Traefik}");

        RateLimitPartitionKey.For(context).Should().Be($"ip:{Visitor}");
    }

    /// <summary>
    /// Verifies that an address the client wrote into <c>X-Forwarded-For</c> itself is never reached:
    /// walking back stops at the first public address, the one Traefik recorded.
    /// </summary>
    [Fact]
    public async Task Ignores_A_Spoofed_Leading_Entry()
    {
        var context = await ForwardAsync(trustPrivateNetworks: true, Caddy, $"198.51.100.9, {Visitor}, {Traefik}");

        RateLimitPartitionKey.For(context).Should().Be($"ip:{Visitor}");
    }

    /// <summary>
    /// Verifies that a proxy whose address reaches the API in its IPv6-mapped form is trusted as the
    /// IPv4 address it maps.
    /// </summary>
    [Fact]
    public async Task Trusts_A_Private_Proxy_In_Its_IPv6_Mapped_Form()
    {
        var context = await ForwardAsync(trustPrivateNetworks: true, $"::ffff:{Caddy}", $"{Visitor}, {Traefik}");

        RateLimitPartitionKey.For(context).Should().Be($"ip:{Visitor}");
    }

    /// <summary>
    /// Verifies that without the setting a private proxy that is not loopback is not believed: the
    /// request is keyed on the proxy's own address.
    /// </summary>
    [Fact]
    public async Task Does_Not_Honour_A_Private_Proxy_Without_The_Setting()
    {
        var context = await ForwardAsync(trustPrivateNetworks: false, Caddy, Visitor);

        RateLimitPartitionKey.For(context).Should().Be($"ip:{Caddy}");
    }

    /// <summary>
    /// Verifies that a signed-in caller is counted by account, whatever address it comes from.
    /// </summary>
    [Fact]
    public async Task Keys_A_Signed_In_Caller_On_The_Account()
    {
        var userId = Guid.NewGuid().ToString();
        var context = await ForwardAsync(trustPrivateNetworks: true, Caddy, $"{Visitor}, {Traefik}");
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId)], "Test"));

        RateLimitPartitionKey.For(context).Should().Be($"u:{userId}");
    }

    /// <summary>
    /// Verifies that a connection with no address is keyed as unknown rather than sharing a bucket
    /// with an account or failing.
    /// </summary>
    [Fact]
    public void Keys_A_Request_Without_An_Address_As_Unknown()
    {
        RateLimitPartitionKey.For(new DefaultHttpContext()).Should().Be("ip:unknown");
    }

    /// <summary>
    /// Verifies that an IPv6 visitor is keyed on the <c>/64</c> its address is in, by <see cref="RateLimitPartitionKey.For"/>
    /// and <see cref="RateLimitPartitionKey.ForAddress"/> alike, so every address of one subscriber's
    /// <c>/64</c> shares one bucket.
    /// </summary>
    [Theory]
    [InlineData("2001:db8:1:2::1")]
    [InlineData("2001:db8:1:2:ffff:ffff:ffff:ffff")]
    [InlineData("2001:db8:1:2:abcd:12:3:4")]
    public void Keys_An_IPv6_Address_On_Its_64_Prefix(string address)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(address);

        RateLimitPartitionKey.For(context).Should().Be("ip:2001:db8:1:2::/64");
        RateLimitPartitionKey.ForAddress(context).Should().Be("ip:2001:db8:1:2::/64");
    }

    /// <summary>
    /// Verifies that IPv6 addresses in different <c>/64</c> prefixes are counted apart.
    /// </summary>
    [Fact]
    public void Keys_Different_IPv6_Prefixes_Apart()
    {
        RateLimitPartitionKey.AddressKey(IPAddress.Parse("2001:db8:1:2::1"))
            .Should().NotBe(RateLimitPartitionKey.AddressKey(IPAddress.Parse("2001:db8:1:3::1")));
    }

    /// <summary>
    /// Verifies that an IPv4 address is keyed as written, and an IPv4-mapped IPv6 one as the IPv4 address
    /// it maps rather than as a <c>/64</c> every IPv4 visitor would share.
    /// </summary>
    [Theory]
    [InlineData(Visitor, $"ip:{Visitor}")]
    [InlineData($"::ffff:{Visitor}", $"ip:{Visitor}")]
    public void Keys_An_IPv4_Address_As_Written(string address, string expected)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(address);

        RateLimitPartitionKey.ForAddress(context).Should().Be(expected);
    }

    /// <summary>
    /// Verifies that an IPv6 visitor behind the trusted proxies is keyed on its <c>/64</c>.
    /// </summary>
    [Fact]
    public async Task Keys_An_IPv6_Visitor_Behind_Proxies_On_Its_64_Prefix()
    {
        var context = await ForwardAsync(trustPrivateNetworks: true, Caddy, $"2001:db8:aa:bb:1:2:3:4, {Traefik}");

        RateLimitPartitionKey.For(context).Should().Be("ip:2001:db8:aa:bb::/64");
    }

    private static async Task<DefaultHttpContext> ForwardAsync(bool trustPrivateNetworks, string remoteAddress, string forwardedFor)
    {
        var options = new ForwardedHeadersOptions();
        ForwardedHeadersSetup.Configure(options, trustPrivateNetworks);
        var middleware = new ForwardedHeadersMiddleware(_ => Task.CompletedTask, NullLoggerFactory.Instance, Options.Create(options));

        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(remoteAddress);
        context.Request.Headers["X-Forwarded-For"] = forwardedFor;
        context.Request.Headers["X-Forwarded-Proto"] = "https";

        await middleware.Invoke(context);
        return context;
    }
}
