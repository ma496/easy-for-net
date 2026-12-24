using Backend.Exceptions;
using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Endpoints.Account;
using Backend.Features.Identity.Endpoints.Roles;
using Backend.Features.Identity.Endpoints.Users;
using Backend.Features.Tenancy.Core.Entities;
using Backend.Features.Tenancy.Endpoints.FeatureValues;
using Backend.Features.Tenancy.Endpoints.Tenants;
using Backend.Tests.Fakes;

namespace Backend.Tests.Features.Identity.Sessions;

/// <summary>
/// Tests that an access change made while the session store cannot be reached is still applied to the sessions it
/// names: the change answers success, nothing can renew them, and a stored job ends them once the store is back.
/// Repeating most of them would not: a deletion cannot be repeated, and roles already saved change nothing.
/// </summary>
public class SessionRevocationOutageTests(App app) : SessionRevocationTestsBase(app)
{
    /// <summary>The changes that end sessions.</summary>
    public enum Change
    {
        RoleDeleted,
        RolePermissionsChanged,
        UserRolesChanged,
        UserDeactivated,
        PasswordReset,
        MemberRemoved,
        MemberRolesReplaced,
        TenantSuspended,
        TenantDeleted,
        TenantIdentifierChanged,
        TenantFeatureChanged,
        EditionFeatureChanged,
    }

    /// <summary>
    /// Verifies one change made during an outage: its jobs fail, and so are retried, until the store is back, and
    /// then end the session the change left standing.
    /// </summary>
    [Theory]
    [InlineData(Change.RoleDeleted)]
    [InlineData(Change.RolePermissionsChanged)]
    [InlineData(Change.UserRolesChanged)]
    [InlineData(Change.UserDeactivated)]
    [InlineData(Change.PasswordReset)]
    [InlineData(Change.MemberRemoved)]
    [InlineData(Change.MemberRolesReplaced)]
    [InlineData(Change.TenantSuspended)]
    [InlineData(Change.TenantDeleted)]
    [InlineData(Change.TenantIdentifierChanged)]
    [InlineData(Change.TenantFeatureChanged)]
    [InlineData(Change.EditionFeatureChanged)]
    public async Task Sessions_Left_By_An_Outage_Are_Ended_By_A_Job(Change change)
    {
        var edition = await CreateEditionAsync();
        var tenant = await CreateTenantOnEditionAsync(edition.Id);
        var firstMember = await CreateAccountWithoutMembershipAsync();
        await MembershipService.AddAsync(tenant.Id, firstMember.Id, [], TestContext.Current.CancellationToken);
        var roleId = await CreateTenantRoleAsync(tenant.Id, Allow.Role_View);
        var otherRoleId = await CreateTenantRoleAsync(tenant.Id, Allow.User_View);
        var account = await CreateTenantUserAsync(tenant.Id, roleId);
        var session = await SessionForAsync(account.Username, tenant.Id);
        var admin = await ClientForAsync((await CreateTenantUserAsync(
            tenant.Id, await CreateTenantRoleAsync(tenant.Id, Allow.Role_Delete, Allow.Role_ChangePermissions, Allow.User_Update))).Username, tenant.Id);
        await SetPlatformAdminAuthTokenAsync();
        var resetToken = await Service<ITokenService>().GenerateTokenAsync(account.Id, TokenPurpose.PasswordReset);
        Guid[] permissions = [await PermissionIdAsync(Allow.Role_Update)];
        var sessionId = SessionIdOf(session);
        Guid[] owners = [account.Id, tenant.Id];
        var faults = Service<SessionStoreFaults>();
        faults.MakeUnreachable(sessionId);
        Array.ForEach(owners, faults.MakeUnrevocable);

        var response = change switch
        {
            Change.RoleDeleted => (await admin.DELETEAsync<RoleDeleteEndpoint, RoleDeleteRequest, RoleDeleteResponse>(
                new() { Id = roleId })).Response,
            Change.RolePermissionsChanged => (await admin.PUTAsync<ChangePermissionsEndpoint, ChangePermissionsRequest, ChangePermissionsResponse>(
                new() { Id = roleId, Permissions = [.. permissions] })).Response,
            Change.UserRolesChanged => (await admin.PUTAsync<UserUpdateEndpoint, UserUpdateRequest, UserUpdateResponse>(
                new() { Id = account.Id, IsActive = true, Roles = [otherRoleId] })).Response,
            Change.UserDeactivated => (await admin.PUTAsync<UserUpdateEndpoint, UserUpdateRequest, UserUpdateResponse>(
                new() { Id = account.Id, IsActive = false, Roles = [roleId] })).Response,
            Change.PasswordReset => await App.CreateClient(new ClientOptions()).POSTAsync<ResetPasswordEndpoint, ResetPasswordRequest>(
                new() { Token = resetToken.Value, Password = "Reset#12345" }),
            Change.MemberRemoved => (await Client.DELETEAsync<TenantMemberRemoveEndpoint, TenantMemberRemoveRequest, TenantMemberRemoveResponse>(
                new() { TenantId = tenant.Id, UserId = account.Id })).Response,
            Change.MemberRolesReplaced => (await Client.PUTAsync<TenantMemberUpdateRolesEndpoint, TenantMemberUpdateRolesRequest, TenantMemberUpdateRolesResponse>(
                new() { TenantId = tenant.Id, UserId = account.Id, Roles = [otherRoleId] })).Response,
            Change.TenantSuspended => (await Client.POSTAsync<TenantSuspendEndpoint, TenantSuspendRequest, TenantSuspendResponse>(
                new() { Id = tenant.Id })).Response,
            Change.TenantDeleted => (await Client.DELETEAsync<TenantDeleteEndpoint, TenantDeleteRequest, TenantDeleteResponse>(
                new() { Id = tenant.Id })).Response,
            Change.TenantIdentifierChanged => (await Client.PUTAsync<TenantUpdateEndpoint, TenantUpdateRequest, TenantUpdateResponse>(
                new() { Id = tenant.Id, Name = tenant.Name, Identifier = NewTenantIdentifier(), EditionId = edition.Id })).Response,
            Change.TenantFeatureChanged => await SetFeatureAsync(FeatureValueProviderNames.Tenant, tenant.Id),
            Change.EditionFeatureChanged => await SetFeatureAsync(FeatureValueProviderNames.Edition, edition.Id),
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        };

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await RefreshStatusAsync(session)).Should().Be(HttpStatusCode.Unauthorized);
        var jobs = StoredRevocationJobs([sessionId, .. owners.Select(id => id.ToString())]);
        jobs.Should().NotBeEmpty();
        foreach (var job in jobs)
        {
            var run = () => AccountMailJobs.RunAsync(App.Services, job);
            await run.Should().ThrowAsync<SessionStoreUnavailableException>("a job that ends without an error is never retried");
        }

        faults.MakeReachable(sessionId);
        Array.ForEach(owners, faults.MakeRevocable);
        (await SessionStore.GetAsync(sessionId, TestContext.Current.CancellationToken)).Should().NotBeNull("the store could not be reached to end it");
        foreach (var job in jobs)
        {
            await AccountMailJobs.RunAsync(App.Services, job);
        }

        await AssertEndedAsync(session);
    }

    /// <summary>
    /// Verifies a caller's own password change during an outage: the session it was made from goes on working, and
    /// a stored job ends the account's other one.
    /// </summary>
    [Fact]
    public async Task A_Password_Change_Keeps_The_Current_Session_And_Ends_The_Other_By_A_Job()
    {
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
        var current = await SessionForAsync(account.Username, tenant.Id);
        var other = await SessionForAsync(account.Username, tenant.Id);
        var otherId = SessionIdOf(other);
        var faults = Service<SessionStoreFaults>();
        faults.MakeUnreachable(otherId);

        var (response, _) = await current.Client.POSTAsync<ChangePasswordEndpoint, ChangePasswordRequest, EmptyResponse>(
            new() { CurrentPassword = TestUsers.DefaultPassword, NewPassword = "Changed#123" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        faults.MakeReachable(otherId);
        (await SessionStore.GetAsync(otherId, TestContext.Current.CancellationToken)).Should().NotBeNull("the store could not be reached to end it");
        foreach (var job in StoredRevocationJobs(otherId, account.Id.ToString()))
        {
            await AccountMailJobs.RunAsync(App.Services, job);
        }

        await AssertEndedAsync(other);
        await AssertAliveAsync(current);
    }

    /// <summary>
    /// Verifies a password change answers success when the store cannot move the current session onto the account's
    /// new security stamp, because the password is saved, and that the session still works and still renews.
    /// </summary>
    [Fact]
    public async Task A_Password_Change_Succeeds_When_The_Current_Session_Cannot_Be_Restamped()
    {
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
        var current = await SessionForAsync(account.Username, tenant.Id);
        var sessionId = SessionIdOf(current);
        var stamp = (await SessionStore.GetAsync(sessionId, TestContext.Current.CancellationToken))!.SecurityStamp;
        var faults = Service<SessionStoreFaults>();
        faults.MakeUnwritable(account.Id);

        var (response, _) = await current.Client.POSTAsync<ChangePasswordEndpoint, ChangePasswordRequest, EmptyResponse>(
            new() { CurrentPassword = TestUsers.DefaultPassword, NewPassword = "Changed#123" });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await SessionStore.GetAsync(sessionId, TestContext.Current.CancellationToken))!.SecurityStamp.Should().Be(stamp, "the store refused the rewrite");
        faults.MakeWritable(account.Id);
        await AssertAliveAsync(current);
    }

    /// <summary>Switches account administration off for a tenant or an edition.</summary>
    private async Task<HttpResponseMessage> SetFeatureAsync(string providerName, Guid providerKey)
        => (await Client.PUTAsync<FeatureValueUpdateEndpoint, FeatureValueUpdateRequest, FeatureValueUpdateResponse>(new()
        {
            ProviderName = providerName,
            ProviderKey = providerKey.ToString(),
            Features = [new() { Name = FeatureNames.Identity_UserManagement, Value = "false" }]
        })).Response;
}
