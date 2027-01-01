using Backend.Features.Identity.Endpoints.Account;
using Backend.Features.Identity.Endpoints.Roles;
using Backend.Features.Identity.Endpoints.Users;
using Backend.Features.Tenancy.Core.Entities;
using Backend.Features.Tenancy.Endpoints.FeatureValues;
using Backend.Features.Tenancy.Endpoints.Tenants;
using Backend.Tests.Fakes;
using TokenRequest = Backend.Features.Identity.Endpoints.Account.TokenRequest;

namespace Backend.Tests.Features.Identity.Sessions;

/// <summary>
/// Tests that an account deleted, or given other access, in the middle of a sign-in or a renewal is left with no
/// session from before the change, although the change ended its sessions before the new one could be found.
/// </summary>
public class SessionIssuanceRaceTests(App app) : SessionRevocationTestsBase(app)
{
    /// <summary>
    /// Verifies the deletion landing just after the new session is stored: the sign-in or renewal fails, and the
    /// session it stored is gone.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_Account_Deleted_While_Its_Session_Is_Issued_Is_Left_With_None(bool renewal)
    {
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
        var admin = await ClientForAsync(
            (await CreateTenantUserAsync(tenant.Id, await CreateTenantRoleAsync(tenant.Id, Allow.User_Delete))).Username, tenant.Id);
        var existing = await SessionForAsync(account.Username, tenant.Id);
        string? issuedSessionId = null;
        Service<SessionStoreFaults>().AfterNextCreate(account.Id, async session =>
        {
            issuedSessionId = session.SessionId;
            var (deleted, _) = await admin.DELETEAsync<UserDeleteEndpoint, UserDeleteRequest, UserDeleteResponse>(new() { Id = account.Id });
            deleted.StatusCode.Should().Be(HttpStatusCode.OK);

            // The deletion swept the account's sessions, this one among them, so it is stored again: the order in
            // which the deletion sweeps first and the session lands second.
            await SessionStore.CreateAsync(session, TestContext.Current.CancellationToken);
        });

        HttpStatusCode status;
        if (renewal)
        {
            status = await RefreshStatusAsync(existing);
        }
        else
        {
            var client = App.CreateClient(new ClientOptions { HandleCookies = false });
            status = (await client.POSTAsync<TokenEndpoint, TokenRequest, ProblemDetails>(
                new() { Username = account.Username, Password = TestUsers.DefaultPassword, TenantIdentifier = tenant.Identifier })).Response.StatusCode;
        }

        ((int)status).Should().BeGreaterThanOrEqualTo(400);
        issuedSessionId.Should().NotBeNull();
        (await SessionStore.GetAsync(issuedSessionId!, TestContext.Current.CancellationToken)).Should().BeNull("nothing else would end it");
    }

    /// <summary>The changes to what a session may do.</summary>
    public enum Change
    {
        RolePermissionsChanged,
        RoleDeleted,
        UserRolesChanged,
        MemberRemoved,
        TenantSuspended,
        TenantIdentifierChanged,
        TenantFeatureChanged,
    }

    /// <summary>The ways a session is issued.</summary>
    public enum Issuance
    {
        SignIn,
        Renewal,
        Switch,
    }

    /// <summary>
    /// Verifies a change to the account's access landing just after the new session is stored: the issuance is
    /// refused, and neither the session, which still grants the old access, nor its refresh token is left.
    /// </summary>
    [Theory]
    [InlineData(Change.RolePermissionsChanged, Issuance.SignIn)]
    [InlineData(Change.RolePermissionsChanged, Issuance.Renewal)]
    [InlineData(Change.RolePermissionsChanged, Issuance.Switch)]
    [InlineData(Change.RoleDeleted, Issuance.SignIn)]
    [InlineData(Change.UserRolesChanged, Issuance.SignIn)]
    [InlineData(Change.MemberRemoved, Issuance.SignIn)]
    [InlineData(Change.MemberRemoved, Issuance.Renewal)]
    [InlineData(Change.TenantSuspended, Issuance.SignIn)]
    [InlineData(Change.TenantSuspended, Issuance.Renewal)]
    [InlineData(Change.TenantSuspended, Issuance.Switch)]
    [InlineData(Change.TenantIdentifierChanged, Issuance.SignIn)]
    [InlineData(Change.TenantFeatureChanged, Issuance.SignIn)]
    public async Task A_Session_Issued_While_Its_Access_Changes_Is_Refused(Change change, Issuance issuance)
    {
        var edition = await CreateEditionAsync();
        var tenant = await CreateTenantOnEditionAsync(edition.Id);
        // The tenant's first member is its administrator, which cannot be removed.
        await MembershipService.AddAsync(tenant.Id, (await CreateAccountWithoutMembershipAsync()).Id, [], TestContext.Current.CancellationToken);
        var other = await CreateTenantAsync();
        var roleId = await CreateTenantRoleAsync(tenant.Id, Allow.User_View);
        var otherRoleId = await CreateTenantRoleAsync(tenant.Id, Allow.Role_View);
        var admin = await ClientForAsync((await CreateTenantUserAsync(
            tenant.Id, await CreateTenantRoleAsync(tenant.Id, Allow.Role_Delete, Allow.Role_ChangePermissions, Allow.User_Update))).Username, tenant.Id);
        var account = await CreateTenantUserAsync(tenant.Id, roleId);
        if (issuance == Issuance.Switch)
        {
            await MembershipService.AddAsync(other.Id, account.Id, [], TestContext.Current.CancellationToken);
        }

        await SetPlatformAdminAuthTokenAsync();
        var permission = await PermissionIdAsync(Allow.Role_View);
        var existing = await SessionForAsync(account.Username, issuance == Issuance.Switch ? other.Id : tenant.Id);
        string? issuedSessionId = null;
        Service<SessionStoreFaults>().AfterNextCreate(account.Id, async session =>
        {
            issuedSessionId = session.SessionId;
            var changed = change switch
            {
                Change.RolePermissionsChanged => (await admin.PUTAsync<ChangePermissionsEndpoint, ChangePermissionsRequest, ChangePermissionsResponse>(
                    new() { Id = roleId, Permissions = [permission] })).Response,
                Change.RoleDeleted => (await admin.DELETEAsync<RoleDeleteEndpoint, RoleDeleteRequest, RoleDeleteResponse>(
                    new() { Id = roleId })).Response,
                Change.UserRolesChanged => (await admin.PUTAsync<UserUpdateEndpoint, UserUpdateRequest, UserUpdateResponse>(
                    new() { Id = account.Id, IsActive = true, Roles = [otherRoleId] })).Response,
                Change.MemberRemoved => (await Client.DELETEAsync<TenantMemberRemoveEndpoint, TenantMemberRemoveRequest, TenantMemberRemoveResponse>(
                    new() { TenantId = tenant.Id, UserId = account.Id })).Response,
                Change.TenantSuspended => (await Client.POSTAsync<TenantSuspendEndpoint, TenantSuspendRequest, TenantSuspendResponse>(
                    new() { Id = tenant.Id })).Response,
                Change.TenantIdentifierChanged => (await Client.PUTAsync<TenantUpdateEndpoint, TenantUpdateRequest, TenantUpdateResponse>(
                    new() { Id = tenant.Id, Name = tenant.Name, Identifier = NewTenantIdentifier(), EditionId = edition.Id })).Response,
                Change.TenantFeatureChanged => (await Client.PUTAsync<FeatureValueUpdateEndpoint, FeatureValueUpdateRequest, FeatureValueUpdateResponse>(new()
                {
                    ProviderName = FeatureValueProviderNames.Tenant,
                    ProviderKey = tenant.Id.ToString(),
                    Features = [new() { Name = FeatureNames.Identity_UserManagement, Value = "false" }]
                })).Response,
                _ => throw new ArgumentOutOfRangeException(nameof(change))
            };
            changed.StatusCode.Should().Be(HttpStatusCode.OK);

            // The change swept the account's sessions, this one among them, so it is stored again: the order in
            // which the change sweeps first and the session lands second.
            await SessionStore.CreateAsync(session, TestContext.Current.CancellationToken);
        });

        var (response, problem) = issuance switch
        {
            Issuance.SignIn => await App.CreateClient(new ClientOptions { HandleCookies = false }).POSTAsync<TokenEndpoint, TokenRequest, ProblemDetails>(
                new() { Username = account.Username, Password = TestUsers.DefaultPassword, TenantIdentifier = tenant.Identifier }),
            Issuance.Renewal => await RefreshAsync(existing),
            Issuance.Switch => await existing.Client.POSTAsync<TenantSwitchEndpoint, TenantSwitchRequest, ProblemDetails>(
                new() { TenantId = tenant.Id }),
            _ => throw new ArgumentOutOfRangeException(nameof(issuance))
        };

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        problem.Errors.Should().ContainSingle().Which.Code.Should().Be(ErrorCodes.SessionAccessChanged.Value);
        issuedSessionId.Should().NotBeNull();
        (await SessionStore.GetAsync(issuedSessionId!, TestContext.Current.CancellationToken)).Should().BeNull("nothing else would end it");
        (await DbContext.AuthTokens.AsNoTracking().AcrossAllTenants()
                .AnyAsync(row => row.SessionId == issuedSessionId, TestContext.Current.CancellationToken))
            .Should().BeFalse("the pair is withdrawn with its session");
    }

    /// <summary>
    /// Verifies a sign-in refused because the account's access changed while its session was issued answers 401
    /// and sets no cookie: an auth cookie would name a session already withdrawn.
    /// </summary>
    [Fact]
    public async Task A_Withdrawn_Sign_In_Sets_No_Cookie()
    {
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
        Service<SessionStoreFaults>().AfterNextCreate(account.Id, _ => DbContext.Users
            .Where(user => user.Id == account.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.SecurityStamp, Guid.NewGuid()), TestContext.Current.CancellationToken));

        var (response, problem) = await App.CreateClient(new ClientOptions { HandleCookies = false }).POSTAsync<TokenEndpoint, TokenRequest, ProblemDetails>(
            new() { Username = account.Username, Password = TestUsers.DefaultPassword, TenantIdentifier = tenant.Identifier });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        problem.Errors.Should().ContainSingle().Which.Code.Should().Be(ErrorCodes.SessionAccessChanged.Value);
        response.Headers.Contains("Set-Cookie").Should().BeFalse("no session stands for a cookie to name");
    }
}