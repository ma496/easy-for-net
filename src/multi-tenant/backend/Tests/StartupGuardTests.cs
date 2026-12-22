using Backend.Features.Identity.Core;
using Backend.Settings;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Backend.Tests;

/// <summary>
/// Tests the startup guards in <c>Program.cs</c> that refuse a deployment still carrying a value only
/// <c>appsettings.json</c> or the local setup ships. Each test boots a host of its own under Production,
/// which stops at the guard - before it reaches the database, Redis or anything another test uses.
/// </summary>
public class StartupGuardTests
{
    private const string PublicUrl = "https://app.example.com";

    /// <summary>
    /// Verifies that the host refuses to start under Production while the JWT issuer or audience is still
    /// the <c>appsettings.json</c> placeholder, the other one having a real value.
    /// </summary>
    [Theory]
    [InlineData(JwtSetting.PlaceholderIssuer, PublicUrl)]
    [InlineData(PublicUrl, JwtSetting.PlaceholderAudience)]
    public void Production_Refuses_A_Placeholder_Jwt_Issuer_Or_Audience(string issuer, string audience)
    {
        using var factory = ProductionHost(issuer, audience, seedPassword: "Deploy-Secret-1");

        var start = () => factory.Services;

        start.Should().Throw<InvalidOperationException>()
            .WithMessage("Auth:Jwt:Issuer and Auth:Jwt:Audience must be supplied through configuration outside development and testing.");
    }

    /// <summary>
    /// Verifies that a real issuer and audience pass the JWT guard: the host goes on to the next guard,
    /// which refuses the local seed password given here so that the host still stops before it starts.
    /// </summary>
    [Fact]
    public void Production_Accepts_A_Real_Jwt_Issuer_And_Audience()
    {
        using var factory = ProductionHost(PublicUrl, PublicUrl, seedPassword: SeedSetting.LocalPassword);

        var start = () => factory.Services;

        start.Should().Throw<InvalidOperationException>().WithMessage("Seed:*")
            .Which.Message.Should().NotContain("Auth:Jwt");
    }

    /// <summary>
    /// A host under Production with a real signing key and the given issuer, audience and seed password.
    /// Settings go through <c>UseSetting</c>, which reaches <c>Program</c> as command-line arguments, so the
    /// guards read them as soon as the builder exists and no environment's appsettings file overrides them.
    /// </summary>
    private static WebApplicationFactory<Program> ProductionHost(string issuer, string audience, string seedPassword) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            b.UseSetting("Auth:Jwt:Key", "a-real-signing-key-of-more-than-thirty-two-characters");
            b.UseSetting("Auth:Jwt:Issuer", issuer);
            b.UseSetting("Auth:Jwt:Audience", audience);
            foreach (var key in new[] { "Seed:PlatformAdminPassword", "Seed:TenantAdminPassword" })
            {
                b.UseSetting(key, seedPassword);
            }
            b.UseSetting("ConnectionStrings:Redis", "localhost:6379");
        });
}
