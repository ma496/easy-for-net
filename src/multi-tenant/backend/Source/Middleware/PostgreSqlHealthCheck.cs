using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Backend.Middleware;

/// <summary>
/// Whether the API can open a connection to its PostgreSQL database, through the same configured
/// <see cref="AppDbContext"/> every request uses.
/// </summary>
/// <param name="dbContext">The application's database context.</param>
public sealed class PostgreSqlHealthCheck(AppDbContext dbContext) : IHealthCheck
{
    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        // CanConnectAsync answers false rather than throwing, so no connection detail reaches the result
        return await dbContext.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : new HealthCheckResult(context.Registration.FailureStatus);
    }
}
