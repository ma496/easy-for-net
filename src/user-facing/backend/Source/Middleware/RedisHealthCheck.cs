using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;

namespace Backend.Middleware;

/// <summary>
/// Whether the API can reach the Redis its sessions live in: a PING over the shared connection the
/// session store uses, so the check sees exactly what a sign-in would.
/// </summary>
/// <param name="multiplexer">The shared Redis connection.</param>
public sealed class RedisHealthCheck(IConnectionMultiplexer multiplexer) : IHealthCheck
{
    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await multiplexer.GetDatabase().PingAsync().WaitAsync(cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception exception) when (exception is RedisException or TimeoutException or ObjectDisposedException)
        {
            // The exception is logged by the health check service; /health/ready writes only the status
            return new HealthCheckResult(context.Registration.FailureStatus, exception: exception);
        }
    }
}
