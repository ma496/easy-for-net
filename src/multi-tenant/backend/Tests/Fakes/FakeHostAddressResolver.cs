using System.Collections.Concurrent;
using System.Net;
using Backend.External.Network;

namespace Backend.Tests.Fakes;

/// <summary>
/// The <see cref="IHostAddressResolver"/> the test host uses: a name resolves to the addresses a test
/// mapped it to with <see cref="Map"/>, and to none otherwise - so no test depends on real DNS, and a
/// name can be made to resolve publicly at one moment and internally the next (DNS rebinding).
/// </summary>
/// <remarks>
/// One instance serves the whole run, so a test maps names no other test uses (a <see cref="Guid"/> in
/// the name).
/// </remarks>
public sealed class FakeHostAddressResolver : IHostAddressResolver
{
    private readonly ConcurrentDictionary<string, IReadOnlyList<IPAddress>> _addresses = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Makes <paramref name="host"/> resolve to <paramref name="addresses"/>, replacing what it resolved to before.</summary>
    public void Map(string host, params string[] addresses)
        => _addresses[host] = [.. addresses.Select(IPAddress.Parse)];

    /// <inheritdoc />
    public Task<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken)
        => Task.FromResult(_addresses.TryGetValue(host, out var addresses) ? addresses : (IReadOnlyList<IPAddress>)[]);
}
