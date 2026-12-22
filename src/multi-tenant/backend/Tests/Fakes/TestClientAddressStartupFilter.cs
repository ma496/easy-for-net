using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace Backend.Tests.Fakes;

/// <summary>
/// Gives each request the test server handles a client address, which the in-process test server does
/// not: the address a test names in <see cref="Header"/>, or else one of its own, new for that request.
/// </summary>
/// <remarks>
/// The rate limiter counts an anonymous request against the address it came from
/// (<c>ip:&lt;address&gt;</c>). Without this, every anonymous request in a run would come from the same
/// non-address and share one bucket, so one test exhausting it would refuse every other. A request
/// that names no address gets a bucket nobody else can reach, and a test that means to exhaust a bucket
/// names the address it shares between its own requests. Addresses are drawn from the IPv6
/// documentation range (<c>2001:db8::/32</c>), which is public as far as the forwarded-headers setup is
/// concerned, so they are never mistaken for a trusted proxy. The limiter counts an IPv6 address by its
/// <c>/64</c>, so the 32 bits after the documentation prefix - inside that <c>/64</c> - are random too:
/// each address drawn is in a <c>/64</c> of its own, and so a bucket of its own. It runs ahead of the application's own
/// pipeline, as a startup filter, so the forwarded-headers middleware and the limiter both see it.
/// </remarks>
internal sealed class TestClientAddressStartupFilter : IStartupFilter
{
    /// <summary>The request header naming the address a request is to come from.</summary>
    public const string Header = "X-Test-Client-Address";

    /// <inheritdoc />
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress =
                    context.Request.Headers.TryGetValue(Header, out var named) && IPAddress.TryParse(named.ToString(), out var address)
                        ? address
                        : NewAddress();
                return nextMiddleware(context);
            });
            next(app);
        };

    /// <summary>
    /// A random address in the IPv6 documentation range, in a <c>/64</c> distinct from every other one a
    /// run draws (bits 32 to 63 are random), so its rate-limit bucket is its own.
    /// </summary>
    public static IPAddress NewAddress()
    {
        var bytes = new byte[16];
        RandomNumberGenerator.Fill(bytes.AsSpan(4));
        bytes[0] = 0x20;
        bytes[1] = 0x01;
        bytes[2] = 0x0d;
        bytes[3] = 0xb8;
        return new IPAddress(bytes);
    }
}
