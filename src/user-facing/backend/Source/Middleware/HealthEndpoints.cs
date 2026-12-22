using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Backend.Middleware;

/// <summary>
/// The API's health endpoints: <c>/health</c> and <c>/health/live</c>, which say the process answers,
/// and <c>/health/ready</c>, which says it can reach what it depends on.
/// </summary>
/// <remarks>
/// <para>
/// <c>/health</c> runs no check, as it always has: the development scripts and the smoke check ask it
/// whether the API is up, and in Development its body names the checkout (DevelopmentHealthResponse).
/// <c>/health/live</c> is the same answer for an orchestrator, touching no dependency, so a database
/// outage never makes the process look dead.
/// </para>
/// <para>
/// <c>/health/ready</c> runs every check tagged <see cref="ReadyTag"/> - PostgreSQL, and Redis wherever
/// sessions live there (everywhere but Testing) - and answers 503 when one fails. Its body names each
/// check and its status, and nothing more: a check's description or exception can carry a host name or
/// a connection string, so it is logged by the health check service and never written to the response.
/// </para>
/// </remarks>
public static class HealthEndpoints
{
    /// <summary>The tag of the checks <c>/health/ready</c> runs.</summary>
    public const string ReadyTag = "ready";

    /// <summary>The name of the PostgreSQL check, as <c>/health/ready</c> reports it.</summary>
    public const string PostgreSqlCheck = "postgresql";

    /// <summary>The name of the Redis check, as <c>/health/ready</c> reports it.</summary>
    public const string RedisCheck = "redis";

    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Registers the health check service with the readiness checks.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="includeRedis">Whether Redis is checked: false under Testing, which has no Redis.</param>
    /// <returns>The service collection.</returns>
    public static IServiceCollection AddAppHealthChecks(this IServiceCollection services, bool includeRedis)
    {
        var checks = services.AddHealthChecks()
                             .AddCheck<PostgreSqlHealthCheck>(PostgreSqlCheck, tags: [ReadyTag], timeout: CheckTimeout);
        if (includeRedis)
        {
            checks.AddCheck<RedisHealthCheck>(RedisCheck, tags: [ReadyTag], timeout: CheckTimeout);
        }

        return services;
    }

    /// <summary>
    /// Maps <c>/health</c>, <c>/health/live</c> and <c>/health/ready</c>, each anonymous.
    /// </summary>
    /// <param name="app">The application.</param>
    public static void MapAppHealthChecks(this WebApplication app)
    {
        // In Development the body also names the checkout the host runs from, so a live check can tell
        // this checkout's API from a stale one answering on the same port.
        var health = app.Environment.IsDevelopment()
            ? DevelopmentHealthResponse.Options(app.Environment.ContentRootPath)
            : new HealthCheckOptions();
        health.Predicate = _ => false;
        app.MapHealthChecks("/health", health).AllowAnonymous();

        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();

        app.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains(ReadyTag),
            ResponseWriter = WriteReadyAsync,
        }).AllowAnonymous();
    }

    /// <summary>
    /// Writes <c>{ "status": ..., "checks": { "&lt;name&gt;": "&lt;status&gt;", ... } }</c>: the names and
    /// statuses of the checks run, never their descriptions or exceptions.
    /// </summary>
    /// <param name="context">The request being answered.</param>
    /// <param name="report">The health report to summarise.</param>
    /// <returns>A task that completes when the body has been written.</returns>
    public static Task WriteReadyAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json";
        var checks = report.Entries.ToDictionary(entry => entry.Key, entry => entry.Value.Status.ToString());
        var body = JsonSerializer.Serialize(new { status = report.Status.ToString(), checks });
        return context.Response.WriteAsync(body);
    }
}
