using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Endpoints.Roles;
using Backend.Features.Identity.Endpoints.Users;
using Backend.Features.Tenancy.Core;
using Backend.Features.Tenancy.Endpoints.Tenants;

namespace Backend.Tests.Features.Identity;

/// <summary>
/// Tests the rule that a tenant which has a tenant administrator keeps one, over every endpoint able to take
/// the last one away. <c>TenantMemberUpdateRolesTests</c> and <c>TenantMemberRemoveTests</c> cover the
/// member endpoints' own answers.
/// </summary>
/// <remarks>
/// The administrator holds a custom role, because administration is the permission to change members' roles
/// and not the built-in role. The caller holds every permission the changes need and not that one, so it
/// never counts as an administrator itself.
/// </remarks>
public class LastTenantAdministratorTests(App app) : SessionRevocationTestsBase(app)
{
    /// <summary>A change that takes administration away from the account or the role a test arranged.</summary>
    public enum Change
    {
        ReplaceRoles,
        Deactivate,
        DeleteUser,
        DeleteRole,
        WithdrawPermission
    }

    public static TheoryData<Change> Changes => [.. Enum.GetValues<Change>()];

    /// <summary>
    /// Verifies that each change is refused when it would leave the tenant with no administrator, that nothing
    /// of it is saved, and that the administrator's session goes on.
    /// </summary>
    [Theory]
    [MemberData(nameof(Changes))]
    public async Task Taking_The_Last_Administrator_Away_Is_Refused(Change change)
    {
        var tenant = await ArrangeAsync();
        var session = await SessionForAsync(tenant.Administrator.Username, tenant.Id);

        var (status, codes) = await ApplyAsync(tenant, change);

        status.Should().Be(HttpStatusCode.BadRequest);
        codes.Should().Equal(ErrorCodes.LastTenantAdministrator.Value);
        (await AdministratorIdsAsync(tenant.Id)).Should().Equal([tenant.Administrator.Id], "a refused change saves nothing");
        await AssertAliveAsync(session);
    }

    /// <summary>
    /// Verifies that each change is made when another member administers the tenant through another role.
    /// </summary>
    [Theory]
    [MemberData(nameof(Changes))]
    public async Task Taking_One_Of_Two_Administrators_Away_Is_Allowed(Change change)
    {
        var tenant = await ArrangeAsync();
        var other = await AddTenantAdministratorAsync(tenant.Id);

        var (status, _) = await ApplyAsync(tenant, change);

        status.Should().Be(HttpStatusCode.OK);
        (await AdministratorIdsAsync(tenant.Id)).Should().Equal(other.Id);
    }

    /// <summary>
    /// Verifies that an administrator who is deactivated does not count, since nobody can sign in as it.
    /// </summary>
    [Fact]
    public async Task An_Inactive_Administrator_Does_Not_Count()
    {
        var tenant = await ArrangeAsync();
        var inactive = await AddTenantAdministratorAsync(tenant.Id);
        await DeactivateDirectlyAsync(inactive.Id);

        var (status, codes) = await ApplyAsync(tenant, Change.DeleteUser);

        status.Should().Be(HttpStatusCode.BadRequest);
        codes.Should().Equal(ErrorCodes.LastTenantAdministrator.Value);
    }

    /// <summary>
    /// Verifies that a tenant already without an administrator is not held to having one: the changes that
    /// take none away are still made, through the user, role and member endpoints alike.
    /// </summary>
    [Fact]
    public async Task A_Tenant_Without_An_Administrator_Can_Still_Be_Changed()
    {
        var tenant = await ArrangeAsync();
        await DeactivateDirectlyAsync(tenant.Administrator.Id);
        var member = await CreateTenantUserAsync(tenant.Id, tenant.OrdinaryRoleId);
        var removed = await CreateTenantUserAsync(tenant.Id, tenant.OrdinaryRoleId);
        var otherRoleId = await CreateTenantRoleAsync(tenant.Id, Allow.Role_View);
        await SetPlatformAdminAuthTokenAsync();

        var (rolesReplaced, _) = await Client
            .PUTAsync<TenantMemberUpdateRolesEndpoint, TenantMemberUpdateRolesRequest, TenantMemberUpdateRolesResponse>(
                new() { TenantId = tenant.Id, UserId = member.Id, Roles = [otherRoleId] });
        var (memberRemoved, _) = await Client
            .DELETEAsync<TenantMemberRemoveEndpoint, TenantMemberRemoveRequest, TenantMemberRemoveResponse>(
                new() { TenantId = tenant.Id, UserId = removed.Id });
        var (roleDeleted, _) = await tenant.Caller
            .DELETEAsync<RoleDeleteEndpoint, RoleDeleteRequest, RoleDeleteResponse>(new() { Id = otherRoleId });
        var (userDeleted, _) = await tenant.Caller
            .DELETEAsync<UserDeleteEndpoint, UserDeleteRequest, UserDeleteResponse>(new() { Id = member.Id });

        rolesReplaced.StatusCode.Should().Be(HttpStatusCode.OK);
        memberRemoved.StatusCode.Should().Be(HttpStatusCode.OK);
        roleDeleted.StatusCode.Should().Be(HttpStatusCode.OK);
        userDeleted.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>
    /// Verifies that deleting every administrator at once keeps the one named last, and deletes the rest.
    /// </summary>
    [Fact]
    public async Task Bulk_Delete_Skips_The_Last_Administrator()
    {
        var tenant = await ArrangeAsync();
        var second = await AddTenantAdministratorAsync(tenant.Id);
        var member = await CreateTenantUserAsync(tenant.Id, tenant.OrdinaryRoleId);

        var (rsp, res) = await tenant.Caller.POSTAsync<UserBulkDeleteEndpoint, UserBulkDeleteRequest, UserBulkDeleteResponse>(
            new() { Ids = [tenant.Administrator.Id, second.Id, member.Id] });

        rsp.StatusCode.Should().Be(HttpStatusCode.OK);
        res.Succeeded.Should().Be(2);
        res.Skipped.Select(row => (row.Id, row.Code)).Should().Equal((second.Id, ErrorCodes.LastTenantAdministrator.Value));
        (await AdministratorIdsAsync(tenant.Id)).Should().Equal(second.Id);
    }

    /// <summary>
    /// Verifies that deactivating every administrator at once keeps the one named last active and signed in,
    /// and deactivates the rest.
    /// </summary>
    [Fact]
    public async Task Bulk_Deactivate_Skips_The_Last_Administrator()
    {
        var tenant = await ArrangeAsync();
        var second = await AddTenantAdministratorAsync(tenant.Id);
        var firstSession = await SessionForAsync(tenant.Administrator.Username, tenant.Id);
        var secondSession = await SessionForAsync(second.Username, tenant.Id);

        var (rsp, res) = await tenant.Caller.POSTAsync<UserBulkSetActiveEndpoint, UserBulkSetActiveRequest, UserBulkSetActiveResponse>(
            new() { Ids = [tenant.Administrator.Id, second.Id], IsActive = false });

        rsp.StatusCode.Should().Be(HttpStatusCode.OK);
        res.Succeeded.Should().Be(1);
        res.Skipped.Select(row => (row.Id, row.Code)).Should().Equal((second.Id, ErrorCodes.LastTenantAdministrator.Value));
        (await AdministratorIdsAsync(tenant.Id)).Should().Equal(second.Id);
        await AssertEndedAsync(firstSession);
        await AssertAliveAsync(secondSession);
    }

    /// <summary>
    /// Verifies that a platform account administering several tenants cannot be deleted from platform scope while
    /// any of them, a suspended one included, has no other administrator.
    /// </summary>
    [Fact]
    public async Task Every_Tenant_The_Account_Administers_Is_Checked()
    {
        var covered = await ArrangeAsync();
        var suspended = await CreateTenantAsync(TenantStatus.Suspended);
        var shared = await CreateDualTenantMemberAsync(covered.Id, suspended.Id);
        await MarkAsPlatformAccountAsync(shared.Id);
        await SetPlatformAdminAuthTokenAsync();

        var (rsp, problem) = await Client.DELETEAsync<UserDeleteEndpoint, UserDeleteRequest, ProblemDetails>(new() { Id = shared.Id });

        rsp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        problem.Errors.Select(error => error.Code).Should().Equal(ErrorCodes.LastTenantAdministrator.Value);
        (await AdministratorIdsAsync(suspended.Id)).Should().Equal(shared.Id);
    }

    /// <summary>
    /// Verifies that a deleted tenant does not keep its last administrator from being deleted.
    /// </summary>
    [Fact]
    public async Task A_Deleted_Tenant_Needs_No_Administrator()
    {
        var tenant = await CreateTenantAsync();
        var account = await CreateAccountWithoutMembershipAsync();
        await MembershipService.AddAsync(tenant.Id, account.Id, [], TestContext.Current.CancellationToken);
        await MarkAsPlatformAccountAsync(account.Id);
        await SetPlatformAdminAuthTokenAsync();
        var (tenantDeleted, _) = await Client.DELETEAsync<TenantDeleteEndpoint, TenantDeleteRequest, TenantDeleteResponse>(new() { Id = tenant.Id });

        var (rsp, _) = await Client.DELETEAsync<UserDeleteEndpoint, UserDeleteRequest, UserDeleteResponse>(new() { Id = account.Id });

        tenantDeleted.StatusCode.Should().Be(HttpStatusCode.OK);
        rsp.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>
    /// Verifies that a change waits for another one in progress in the same tenant and is judged by what that one
    /// leaves: the other administrator goes while the request is waiting, so the request is refused.
    /// </summary>
    [Fact]
    public async Task A_Change_Waits_For_The_One_In_Progress()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var tenant = await ArrangeAsync();
        var other = await AddTenantAdministratorAsync(tenant.Id);
        await using var transaction = await DbContext.Database.BeginTransactionAsync(cancellationToken);
        await Service<ITenantLock>().AcquireAsync([tenant.Id], cancellationToken);
        await DeactivateDirectlyAsync(other.Id);

        // Without the lock the request would answer at once, counting on the administrator going here.
        var request = ApplyAsync(tenant, Change.DeleteUser);
        var first = await Task.WhenAny(request, Task.Delay(TimeSpan.FromSeconds(1), cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        var (status, codes) = await request;

        first.Should().NotBe(request, "the tenant is locked");
        status.Should().Be(HttpStatusCode.BadRequest);
        codes.Should().Equal(ErrorCodes.LastTenantAdministrator.Value);
        (await AdministratorIdsAsync(tenant.Id)).Should().Equal(tenant.Administrator.Id);
    }

    /// <summary>
    /// What a test works on: a tenant, its only administrator, the custom role that makes it one, a role that
    /// does not, and a client signed in as a caller that administers nothing.
    /// </summary>
    private sealed record Arrangement(Guid Id, User Administrator, Guid AdministratorRoleId, Guid OrdinaryRoleId, HttpClient Caller);

    private async Task<Arrangement> ArrangeAsync()
    {
        var tenantId = (await CreateTenantAsync()).Id;
        var administratorRoleId = await CreateTenantRoleAsync(tenantId, Allow.TenantMember_UpdateRoles, Allow.User_View);
        var ordinaryRoleId = await CreateTenantRoleAsync(tenantId, Allow.User_View);
        var callerRoleId = await CreateTenantRoleAsync(
            tenantId, Allow.User_Update, Allow.User_Delete, Allow.Role_Delete, Allow.Role_ChangePermissions);
        var administrator = await CreateTenantUserAsync(tenantId, administratorRoleId);
        var caller = await CreateTenantUserAsync(tenantId, callerRoleId);

        return new(tenantId, administrator, administratorRoleId, ordinaryRoleId, await ClientForAsync(caller.Username, tenantId));
    }

    /// <summary>Sends the change as the arranged caller, and returns the status and the codes of a refusal.</summary>
    private async Task<(HttpStatusCode Status, List<string?> Codes)> ApplyAsync(Arrangement tenant, Change change)
    {
        var (rsp, problem) = change switch
        {
            Change.ReplaceRoles => await tenant.Caller.PUTAsync<UserUpdateEndpoint, UserUpdateRequest, ProblemDetails>(
                new() { Id = tenant.Administrator.Id, IsActive = true, Roles = [tenant.OrdinaryRoleId] }),
            Change.Deactivate => await tenant.Caller.PUTAsync<UserUpdateEndpoint, UserUpdateRequest, ProblemDetails>(
                new() { Id = tenant.Administrator.Id, IsActive = false, Roles = [tenant.AdministratorRoleId] }),
            Change.DeleteUser => await tenant.Caller.DELETEAsync<UserDeleteEndpoint, UserDeleteRequest, ProblemDetails>(
                new() { Id = tenant.Administrator.Id }),
            Change.DeleteRole => await tenant.Caller.DELETEAsync<RoleDeleteEndpoint, RoleDeleteRequest, ProblemDetails>(
                new() { Id = tenant.AdministratorRoleId }),
            Change.WithdrawPermission => await tenant.Caller.PUTAsync<ChangePermissionsEndpoint, ChangePermissionsRequest, ProblemDetails>(
                new() { Id = tenant.AdministratorRoleId, Permissions = [await PermissionIdAsync(Allow.User_View)] }),
            _ => throw new ArgumentOutOfRangeException(nameof(change), change, null)
        };

        return (rsp.StatusCode, [.. (problem?.Errors ?? []).Select(error => error.Code)]);
    }

    /// <summary>Deactivates an account straight in the database, past every endpoint.</summary>
    private async Task DeactivateDirectlyAsync(Guid userId)
        => await DbContext.Users
            .Where(user => user.Id == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.IsActive, false), TestContext.Current.CancellationToken);
}