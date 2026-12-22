using System.Text.Json;
using Backend.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Backend.Tests.Middleware;

/// <summary>
/// Tests the health endpoints outside Development: <c>/health</c> and <c>/health/live</c> answer with
/// the framework's plain status and no path from the server's disk, and <c>/health/ready</c> names the
/// checks it ran and nothing more.
/// </summary>
public class HealthEndpointTests(App app) : AppTestsBase(app)
{
    /// <summary>
    /// Verifies that an anonymous caller gets the plain status, with no repository root in it.
    /// </summary>
    [Fact]
    public async Task Answers_Plain_Status_Without_Repository_Root()
    {
        var response = await Client.GetAsync("/health", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.Should().Be("Healthy");
        body.Should().NotContain("repoRoot");
    }

    /// <summary>
    /// Verifies that the liveness endpoint answers an anonymous caller with the plain status and runs no
    /// dependency check.
    /// </summary>
    [Fact]
    public async Task Live_Answers_Plain_Status()
    {
        var response = await Client.GetAsync("/health/live", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.Should().Be("Healthy");
    }

    /// <summary>
    /// Verifies that the readiness endpoint answers an anonymous caller, reports PostgreSQL healthy, and
    /// leaves Redis out under Testing, which has none.
    /// </summary>
    [Fact]
    public async Task Ready_Reports_PostgreSql()
    {
        var response = await Client.GetAsync("/health/ready", TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (response.Content.Headers.ContentType?.MediaType).Should().Be("application/json");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        body.RootElement.GetProperty("status").GetString().Should().Be("Healthy");
        var checks = body.RootElement.GetProperty("checks");
        checks.GetProperty(HealthEndpoints.PostgreSqlCheck).GetString().Should().Be("Healthy");
        checks.TryGetProperty(HealthEndpoints.RedisCheck, out _).Should().BeFalse();
    }

    /// <summary>
    /// Verifies that the readiness body carries each check's name and status only - never a check's
    /// description or exception, which can name a host or hold a connection string.
    /// </summary>
    [Fact]
    public async Task Ready_Body_Holds_Names_And_Statuses_Only()
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var entry = new HealthReportEntry(
            HealthStatus.Unhealthy,
            "Host=db;Password=secret",
            TimeSpan.Zero,
            new InvalidOperationException("Password=secret"),
            null);
        var report = new HealthReport(
            new Dictionary<string, HealthReportEntry> { [HealthEndpoints.PostgreSqlCheck] = entry },
            TimeSpan.Zero);

        await HealthEndpoints.WriteReadyAsync(context, report);

        context.Response.Body.Position = 0;
        var body = await new StreamReader(context.Response.Body).ReadToEndAsync(TestContext.Current.CancellationToken);
        body.Should().Be("""{"status":"Unhealthy","checks":{"postgresql":"Unhealthy"}}""");
    }
}
