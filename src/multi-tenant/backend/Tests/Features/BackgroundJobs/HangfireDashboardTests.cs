using Backend.Features.Identity.Core.Entities;
using Backend.Tests.Features.Tenancy;
using Backend.Tests.Seeder;

namespace Backend.Tests.Features.BackgroundJobs;

/// <summary>
/// Tests the background-job dashboard as the endpoint it actually is: a request to the path it is
/// mounted on, over HTTP, answered by the pipeline the application runs, with real sessions.
/// </summary>
/// <remarks>
/// <para>
/// What opens the dashboard is <see cref="Backend.Permissions.Allow.Hangfire_Dashboard"/>, a
/// platform-scoped permission. So a caller is refused when it lacks the permission - the platform tier
/// on its own included - and when it holds it only in a scope that does not count: a platform account
/// acting inside a tenant carries that tenant's grants alone, and a tenant role never carries a
/// platform-scoped permission into a session, even when its rows name one.
/// </para>
/// <para>
/// Each refusal is asserted beside a caller who is served, because a refusal is only evidence of a gate
/// if the surface is there to be gated. <c>HangfireAuthorizationFilterTests</c> exercises the decision
/// itself over principals; this test proves the decision is wired into the pipeline and that the
/// session's scope is what keeps the permission out of a tenant.
/// </para>
/// </remarks>
public class HangfireDashboardTests(App app) : TenancyTestsBase(app)
{
    /// <summary>The path the dashboard is mounted on.</summary>
    private const string DashboardPath = "/hangfire";

    /// <summary>
    /// Verifies that an anonymous caller, a tenant member and a platform account without the dashboard
    /// permission are refused, and that the seeded platform administrator - whose role the startup
    /// reconciliation grants every platform-scoped permission - is served it.
    /// </summary>
    [Fact]
    public async Task Refuses_Every_Caller_Without_The_Dashboard_Permission()
    {
        ClearAuthToken();

        var anonymous = await Client.GetAsync(DashboardPath, TestContext.Current.CancellationToken);

        anonymous.StatusCode.Should().Be(
            HttpStatusCode.Unauthorized,
            "an unauthenticated caller holds no permission at all, and is challenged rather than told the surface exists");

        // A member of a tenant holding a tenant-tier permission, signed in with a real session.
        var tenantCaller = await ClientForAsync("limited");

        (await tenantCaller.GetAsync(DashboardPath, TestContext.Current.CancellationToken)).StatusCode.Should().Be(
            HttpStatusCode.Forbidden,
            "a tenant's own authority is authenticated and still not enough");

        // A platform account acting in no tenant, granted platform authority - just not the dashboard.
        var platformAccount = await CreatePlatformAccountAsync(Allow.Tenant_View);
        var platformCaller = await ClientForAsync(platformAccount.Username);

        (await platformCaller.GetAsync(DashboardPath, TestContext.Current.CancellationToken)).StatusCode.Should().Be(
            HttpStatusCode.Forbidden,
            "the platform tier names the account's tier, not what it may do: without the permission it is refused");

        await SetPlatformAdminAuthTokenAsync();

        var platformAdministrator = await Client.GetAsync(DashboardPath, TestContext.Current.CancellationToken);

        platformAdministrator.StatusCode.Should().Be(
            HttpStatusCode.OK,
            "the seeded platform administrator holds every platform-scoped permission, which is what makes the refusals above the gate's doing");

        var body = await platformAdministrator.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        body.Should().Contain("<html", "what the platform administrator is served is the dashboard rather than an empty page");
    }

    /// <summary>
    /// Verifies that the startup reconciliation grants the dashboard permission to the seeded platform
    /// administrator role, and to neither seeded tenant's administrator role.
    /// </summary>
    [Fact]
    public async Task Startup_Grants_The_Permission_To_The_Platform_Administrator_Role_Alone()
    {
        using var platformScope = TenantContext.BeginPlatformScope();

        var holders = await DbContext.RolePermissions
            .AsNoTracking()
            .Where(rolePermission => rolePermission.Permission.Name == Allow.Hangfire_Dashboard
                                     && (rolePermission.RoleId == TestRoles.PlatformAdminRoleId
                                         || rolePermission.RoleId == TestRoles.AdminRoleId
                                         || rolePermission.RoleId == TestRoles.SecondTenantAdminRoleId))
            .Select(rolePermission => rolePermission.RoleId)
            .ToListAsync(TestContext.Current.CancellationToken);

        holders.Should().Equal(
            [TestRoles.PlatformAdminRoleId],
            "the permission is platform-scoped, so the platform administrator role receives it and a tenant's administrator role never does");
    }

    /// <summary>
    /// Verifies that a platform account granted only the dashboard permission is served the dashboard.
    /// </summary>
    [Fact]
    public async Task Opens_To_A_Platform_Account_Granted_The_Permission()
    {
        var account = await CreatePlatformAccountAsync(Allow.Hangfire_Dashboard);
        var client = await ClientForAsync(account.Username);

        var response = await client.GetAsync(DashboardPath, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(
            HttpStatusCode.OK,
            "the dashboard permission, granted through a platform role and exercised in no tenant, is exactly what opens it");
    }

    /// <summary>
    /// Verifies that a platform account holding the permission on its platform role is refused while it
    /// acts inside a tenant, even when the tenant role it holds there names the permission too, and is
    /// served once it acts in no tenant again.
    /// </summary>
    [Fact]
    public async Task Refuses_A_Platform_Account_Acting_Inside_A_Tenant()
    {
        var tenant = await CreateTenantAsync();

        // Written to the store directly: the role endpoints refuse a platform-scoped permission on a
        // tenant role, so this is the row they would never write - and the session must still ignore it.
        var tenantRoleId = await CreateTenantRoleAsync(tenant.Id, Allow.Hangfire_Dashboard);
        var account = await CreateTenantUserAsync(tenant.Id, tenantRoleId);
        await UserService.AssignRoleAsync(account.Id, await CreatePlatformRoleAsync(Allow.Hangfire_Dashboard));
        await MarkAsPlatformAccountAsync(account.Id);

        var insideTenant = await ClientForAsync(account.Username, tenant.Id);

        (await insideTenant.GetAsync(DashboardPath, TestContext.Current.CancellationToken)).StatusCode.Should().Be(
            HttpStatusCode.Forbidden,
            "a session acting inside a tenant carries only tenant-scope grants, so the platform-scoped permission is not in it");

        var inPlatformScope = await ClientForAsync(account.Username);

        (await inPlatformScope.GetAsync(DashboardPath, TestContext.Current.CancellationToken)).StatusCode.Should().Be(
            HttpStatusCode.OK,
            "the same account acting in no tenant carries its platform role's grants, which is what makes the refusal above the scope's doing");
    }

    /// <summary>
    /// Creates a platform account holding no membership and one platform role granting exactly the
    /// permissions named, so it signs in to platform scope with that authority and nothing else.
    /// </summary>
    /// <param name="permissions">The permission names its platform role is to hold.</param>
    /// <returns>The created account.</returns>
    private async Task<User> CreatePlatformAccountAsync(params string[] permissions)
    {
        var account = await CreateAccountWithoutMembershipAsync();
        await UserService.AssignRoleAsync(account.Id, await CreatePlatformRoleAsync(permissions));
        await MarkAsPlatformAccountAsync(account.Id);
        return account;
    }

    /// <summary>
    /// Creates a role belonging to no tenant and holding exactly the permissions named.
    /// </summary>
    /// <param name="permissions">The permission names the role is to hold.</param>
    /// <returns>The identifier of the created role.</returns>
    private async Task<Guid> CreatePlatformRoleAsync(params string[] permissions)
    {
        using var platformScope = TenantContext.BeginPlatformScope();

        var role = new Role
        {
            SystemCreated = false,
            Name = $"Platform role {Guid.NewGuid():N}",
            Description = "Platform role made by a dashboard test"
        };
        DbContext.Roles.Add(role);
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        var permissionIds = await DbContext.Permissions
            .AsNoTracking()
            .Where(permission => permissions.Contains(permission.Name))
            .Select(permission => permission.Id)
            .ToListAsync(TestContext.Current.CancellationToken);

        DbContext.RolePermissions.AddRange(permissionIds.Select(permissionId => new RolePermission
        {
            RoleId = role.Id,
            PermissionId = permissionId
        }));
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        return role.Id;
    }
}
