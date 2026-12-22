using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;

namespace Backend.Middleware;

/// <summary>
/// The per-address half of the <c>email-send</c> limit: how many account emails one email address may be
/// sent in a window - 3 per 15 minutes by default (<c>RateLimit:EmailSend:AddressPermitLimit</c> and
/// <c>RateLimit:EmailSend:AddressWindowMinutes</c>) - whether or not an account holds the address.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why in the handler.</b> The per-IP half is the <c>email-send</c> policy, counted by the limiter
/// middleware before the body is read. The address is only known once the request is bound, so an endpoint
/// that sends mail to an address the caller names asks <see cref="TryAcquireAsync"/> in its handler, after
/// validation - a request that fails validation spends no permit - and before it looks up anything that
/// differs between a known and an unknown address. A refusal is therefore identical, and costs the same
/// work, for an address that has an account and one that has none: it reveals nothing.
/// </para>
/// <para>
/// <b>The key.</b> The address normalized as the <c>User</c> entity normalizes its email columns
/// (<see cref="Normalize"/>: trimmed, lower-cased invariantly), so <c>Ann@Example.com </c> and
/// <c>ann@example.com</c> share a bucket, then hashed with SHA-256: every key is the same small size
/// whatever the caller sent, and the limiter holds only a fixed-size hash of each address.
/// </para>
/// <para>
/// <b>Bounded memory.</b> The buckets are partitions of one <see cref="PartitionedRateLimiter{TResource}"/>
/// of fixed windows. Its heartbeat replenishes them and removes a partition once it has been idle - its
/// window rolled over with no request since - for about ten seconds, disposing the limiter it held. An
/// address's entry therefore lives at most one window and a few seconds past its last request, and the
/// number held is the number of distinct addresses asked for within one window, which the per-IP limit
/// bounds for each visitor. Like every limit here it is per API process (the shipped compose runs one).
/// </para>
/// <para>
/// <b>Accepted trade-offs.</b> <c>account/resend-verify-email</c> takes an email address or a username and
/// counts the identifier as typed, since resolving one to the other would be a lookup before the check: an
/// account's email and its username are two allowances, so it can be mailed at most twice the figure. And
/// anybody can spend another person's allowance by asking for their address; that person then still holds
/// the reset or verification links those requests mailed them - each valid for 15 minutes and none revoked
/// by a newer one, so with the default window the last one sent stays valid until that window has ended.
/// </para>
/// <para>
/// A refusal is answered exactly as the limiter middleware answers one (<see cref="RateLimitRejection.RefuseAsync"/>):
/// 429 <c>tooManyRequests</c> with <c>Retry-After</c>, no database work. Under <c>Testing</c> it is no
/// limit unless configuration sets one (see <see cref="RateLimitPolicies"/>).
/// </para>
/// </remarks>
public sealed class EmailAddressRateLimiter : IDisposable
{
    private readonly PartitionedRateLimiter<string> limiter;

    /// <summary>
    /// Creates the limiter, every address's bucket built from <paramref name="windowOptions"/>.
    /// </summary>
    /// <param name="windowOptions">The fixed-window figures each address's bucket is created with.</param>
    public EmailAddressRateLimiter(Func<FixedWindowRateLimiterOptions> windowOptions)
    {
        limiter = PartitionedRateLimiter.Create<string, string>(key =>
            RateLimitPartition.GetFixedWindowLimiter(key, _ => windowOptions()));
    }

    /// <summary>
    /// Counts one email to <paramref name="address"/>. When the address's allowance is spent, answers
    /// <paramref name="httpContext"/> with the coded 429 and marks the response started, so the handler
    /// must return at once without sending anything.
    /// </summary>
    /// <param name="httpContext">The request asking for the email.</param>
    /// <param name="address">The address as the caller sent it; normalized here.</param>
    /// <param name="cancellationToken">Token used to cancel the write.</param>
    /// <returns><see langword="true"/> when the email may go ahead; <see langword="false"/> when the request was refused.</returns>
    public async Task<bool> TryAcquireAsync(HttpContext httpContext, string address, CancellationToken cancellationToken)
    {
        using var lease = limiter.AttemptAcquire(KeyFor(address));
        if (lease.IsAcquired)
        {
            return true;
        }

        await RateLimitRejection.RefuseAsync(httpContext, lease, cancellationToken);
        return false;
    }

    /// <summary>The address as the <c>User</c> entity normalizes its email columns: trimmed and lower-cased invariantly.</summary>
    private static string Normalize(string address) => address.Trim().ToLowerInvariant();

    /// <summary>The bucket key for <paramref name="address"/>: the SHA-256 of its normalized form, in hex.</summary>
    private static string KeyFor(string address)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(address))));

    /// <inheritdoc />
    public void Dispose() => limiter.Dispose();
}
