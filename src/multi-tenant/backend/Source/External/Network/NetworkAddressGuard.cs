using System.Net;
using System.Net.Sockets;

namespace Backend.External.Network;

/// <summary>What <see cref="NetworkAddressGuard.CheckAsync"/> found a host to be.</summary>
public enum HostAddressCheck
{
    /// <summary>Every address the host stands for is a public one.</summary>
    Public,

    /// <summary>The host is internal on its face, or at least one address it resolves to is.</summary>
    Internal,

    /// <summary>The name resolved to no address - it does not exist, or the lookup failed or timed out.</summary>
    Unresolved,
}

/// <summary>Resolves a host name to its addresses - the seam the tests replace, so no test depends on real DNS.</summary>
public interface IHostAddressResolver
{
    /// <summary>
    /// The addresses <paramref name="host"/> resolves to, or none when it does not resolve, the lookup
    /// fails or it takes longer than the resolver allows.
    /// </summary>
    Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken);
}

/// <summary>Default <see cref="IHostAddressResolver"/>: the system resolver, given <see cref="Timeout"/> to answer.</summary>
[NoDirectUse]
public sealed class DnsHostAddressResolver : IHostAddressResolver
{
    /// <summary>How long a lookup may take before the name counts as unresolved.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    /// <inheritdoc />
    public async Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        try
        {
            return await Dns.GetHostAddressesAsync(host, cancellationToken).WaitAsync(Timeout, cancellationToken);
        }
        catch (Exception exception) when (exception is SocketException or TimeoutException or ArgumentException
                                          || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return [];
        }
    }
}

/// <summary>
/// Decides whether a host a tenant administrator chose may be connected to: refused when it is
/// internal on its face (<see cref="InternalAddress.IsInternalHostName"/>) or when any address it
/// resolves to is internal (<see cref="InternalAddress.IsInternal"/>).
/// </summary>
/// <remarks>
/// A check made when the value is saved proves nothing about the moment it is used - a name can be
/// re-pointed at an internal address afterwards (DNS rebinding) - so the code that connects checks again,
/// right before it connects, and connects only to a host found <see cref="HostAddressCheck.Public"/>.
/// </remarks>
public sealed class NetworkAddressGuard(IHostAddressResolver resolver)
{
    /// <summary>Classifies <paramref name="host"/>, resolving it when it is a name.</summary>
    public async Task<HostAddressCheck> CheckAsync(string host, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(host);

        if (InternalAddress.IsInternalHostName(host, out var literal))
        {
            return HostAddressCheck.Internal;
        }

        if (literal is not null)
        {
            return HostAddressCheck.Public;
        }

        var addresses = await resolver.ResolveAsync(InternalAddress.Normalize(host), cancellationToken);
        if (addresses.Count == 0)
        {
            return HostAddressCheck.Unresolved;
        }

        return addresses.Any(InternalAddress.IsInternal) ? HostAddressCheck.Internal : HostAddressCheck.Public;
    }
}
