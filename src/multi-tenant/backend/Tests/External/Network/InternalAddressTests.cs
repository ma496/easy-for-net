using System.Net;
using Backend.External.Network;
using Backend.Tests.Fakes;

namespace Backend.Tests.External.Network;

/// <summary>
/// Tests for <see cref="InternalAddress"/> and <see cref="NetworkAddressGuard"/>: which IPv4 and IPv6
/// addresses, IP literals and host names count as internal, and how a resolved name is judged.
/// </summary>
public class InternalAddressTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("127.255.255.254")]
    [InlineData("0.0.0.0")]
    [InlineData("10.0.0.5")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.1.10")]
    [InlineData("169.254.169.254")]
    [InlineData("100.64.0.1")]
    [InlineData("198.18.0.1")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("fc00::1")]
    [InlineData("fd12:3456:789a::1")]
    [InlineData("fe80::1")]
    [InlineData("fec0::1")]
    [InlineData("ff02::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:10.0.0.5")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("::10.0.0.5")]
    [InlineData("64:ff9b::a9fe:a9fe")]
    [InlineData("2002:0a00:0005::1")]
    [InlineData("100::1")]
    public void Internal_Addresses_Are_Internal(string address)
        => InternalAddress.IsInternal(IPAddress.Parse(address)).Should().BeTrue();

    [Theory]
    [InlineData("93.184.216.34")]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("100.128.0.1")]
    [InlineData("203.0.113.10")]
    [InlineData("192.0.2.1")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("2001:db8::1")]
    [InlineData("::ffff:93.184.216.34")]
    [InlineData("2002:5db8:d822::1")]
    public void Public_Addresses_Are_Not_Internal(string address)
        => InternalAddress.IsInternal(IPAddress.Parse(address)).Should().BeFalse();

    [Theory]
    [InlineData("localhost")]
    [InlineData("localhost.")]
    [InlineData("LOCALHOST")]
    [InlineData("redis")]
    [InlineData("postgres")]
    [InlineData("mail.localhost")]
    [InlineData("printer.local")]
    [InlineData("metadata.google.internal")]
    [InlineData("router.home.arpa")]
    [InlineData("127.0.0.1")]
    [InlineData("127.1")]
    [InlineData("2130706433")]
    [InlineData("0x7f000001")]
    [InlineData("[::1]")]
    [InlineData("::ffff:10.0.0.5")]
    [InlineData(" 10.0.0.5 ")]
    [InlineData("")]
    public void Internal_Host_Names_Are_Internal_Without_A_Lookup(string host)
        => InternalAddress.IsInternalHostName(host, out _).Should().BeTrue();

    [Theory]
    [InlineData("smtp.example.com")]
    [InlineData("smtp.example.com.")]
    [InlineData("mail.local-provider.com")]
    [InlineData("93.184.216.34")]
    [InlineData("[2606:4700:4700::1111]")]
    public void Public_Host_Names_Are_Not_Internal_On_Their_Face(string host)
        => InternalAddress.IsInternalHostName(host, out _).Should().BeFalse();

    [Fact]
    public async Task Guard_Judges_A_Name_By_Every_Address_It_Resolves_To()
    {
        var resolver = new FakeHostAddressResolver();
        resolver.Map("public.example.com", "93.184.216.34", "2606:4700:4700::1111");
        resolver.Map("mixed.example.com", "93.184.216.34", "10.0.0.5");
        resolver.Map("metadata.example.com", "169.254.169.254");
        resolver.Map("mapped.example.com", "::ffff:127.0.0.1");
        var guard = new NetworkAddressGuard(resolver);
        var cancellationToken = TestContext.Current.CancellationToken;

        (await guard.CheckAsync("public.example.com", cancellationToken)).Should().Be(HostAddressCheck.Public);
        (await guard.CheckAsync("public.example.com.", cancellationToken)).Should().Be(HostAddressCheck.Public);
        (await guard.CheckAsync("mixed.example.com", cancellationToken)).Should().Be(HostAddressCheck.Internal, "one internal address is enough");
        (await guard.CheckAsync("metadata.example.com", cancellationToken)).Should().Be(HostAddressCheck.Internal);
        (await guard.CheckAsync("mapped.example.com", cancellationToken)).Should().Be(HostAddressCheck.Internal);
        (await guard.CheckAsync("nowhere.example.com", cancellationToken)).Should().Be(HostAddressCheck.Unresolved);
        (await guard.CheckAsync("localhost", cancellationToken)).Should().Be(HostAddressCheck.Internal);
        (await guard.CheckAsync("10.0.0.5", cancellationToken)).Should().Be(HostAddressCheck.Internal);
        (await guard.CheckAsync("203.0.113.10", cancellationToken)).Should().Be(HostAddressCheck.Public);
    }
}
