using System.Security.Claims;

namespace Backend.Middleware;

/// <summary>
/// Names the bucket the global rate limiter counts a request in: the signed-in account, else the
/// address the request came from.
/// </summary>
/// <remarks>
/// The two kinds of key carry different prefixes - <c>u:</c> and <c>ip:</c> - so an account id can
/// never be the same text as an address and share its bucket. The address is the one
/// <see cref="ForwardedHeadersSetup"/> lets the forwarded-headers middleware settle on, so behind
/// trusted proxies it is the visitor's own, not the last proxy's.
/// </remarks>
static class RateLimitPartitionKey
{
    /// <summary>
    /// The partition key for <paramref name="context"/>.
    /// </summary>
    /// <param name="context">The request being counted.</param>
    /// <returns><c>u:&lt;userId&gt;</c> for a signed-in caller, otherwise <c>ip:&lt;address&gt;</c>
    /// (<c>ip:unknown</c> when the connection has no address).</returns>
    public static string For(HttpContext context)
    {
        var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!string.IsNullOrEmpty(userId))
        {
            return $"u:{userId}";
        }

        return $"ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";
    }
}
