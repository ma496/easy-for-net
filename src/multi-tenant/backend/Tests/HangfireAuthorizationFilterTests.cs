using System.Security.Claims;
using Backend.Features.Identity.Core;

namespace Backend.Tests;

/// <summary>
/// Tests that the background-job dashboard opens to an authenticated caller holding
/// <see cref="Allow.Hangfire_Dashboard"/> and to nobody else - a role name, the platform tier on its own
/// and any other permission included.
/// </summary>
/// <remarks>
/// The rule is exercised over principals rather than through a fabricated dashboard request, so each
/// case reads as the caller it describes. That the permission never reaches a session acting inside a
/// tenant is the session's doing, not the filter's, so it is proved over HTTP with real sessions in
/// <c>HangfireDashboardTests</c>, which also proves the rule is wired into the pipeline.
/// </remarks>
public class HangfireAuthorizationFilterTests
{
    /// <summary>
    /// Verifies that the dashboard is open to an authenticated holder of the dashboard permission and to
    /// nobody else.
    /// </summary>
    [Fact]
    public void Dashboard_Requires_The_Dashboard_Permission()
    {
        HangfireAuthorizationFilter.IsAuthorized(Principal(authenticated: false))
            .Should().BeFalse("an unauthenticated caller carries no claim at all");

        HangfireAuthorizationFilter.IsAuthorized(
                Principal(authenticated: false, Permission(Allow.Hangfire_Dashboard)))
            .Should().BeFalse("the claim is not what authenticates a caller: an unauthenticated principal opens nothing");

        HangfireAuthorizationFilter.IsAuthorized(
                Principal(authenticated: true, new Claim(ClaimTypes.Role, "Admin")))
            .Should().BeFalse("a tenant may define a role named Admin, so a role name is never an authorization input");

        HangfireAuthorizationFilter.IsAuthorized(
                Principal(authenticated: true, PlatformTier()))
            .Should().BeFalse("the platform tier names the account's tier, not what it may do");

        HangfireAuthorizationFilter.IsAuthorized(
                Principal(authenticated: true, PlatformTier(), Permission(Allow.Tenant_View), Permission(Allow.Settings_Update)))
            .Should().BeFalse("no other permission opens the dashboard, whatever tier it belongs to");

        HangfireAuthorizationFilter.IsAuthorized(
                Principal(authenticated: true, Permission(Allow.Hangfire_Dashboard)))
            .Should().BeTrue("the dashboard permission is what the dashboard is gated on");
    }

    /// <summary>
    /// Builds the principal a request would be authenticated as, so a case reads as the caller it
    /// describes rather than as the identity objects behind it.
    /// </summary>
    /// <param name="authenticated">Whether the identity authenticated at all.</param>
    /// <param name="claims">The claims it carries.</param>
    /// <returns>The principal.</returns>
    private static ClaimsPrincipal Principal(bool authenticated, params Claim[] claims)
        => new(new ClaimsIdentity(claims, authenticationType: authenticated ? "Test" : null));

    /// <summary>
    /// A permission claim in the shape the application issues - the claim type the filter reads, so a
    /// case cannot pass by carrying its permission under a claim type nothing looks at.
    /// </summary>
    /// <param name="permission">The permission name.</param>
    /// <returns>The claim.</returns>
    private static Claim Permission(string permission) => new(ClaimConstants.Permission, permission);

    /// <summary>
    /// The account-tier claim in the shape the application issues it.
    /// </summary>
    /// <returns>The claim.</returns>
    private static Claim PlatformTier() => new(ClaimConstants.IsPlatform, bool.TrueString);
}
