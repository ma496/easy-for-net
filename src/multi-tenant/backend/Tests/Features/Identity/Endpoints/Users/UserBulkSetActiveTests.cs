using Backend.Base.Dto;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Core.Sessions;
using Backend.Features.Identity.Endpoints.Users;
using Backend.Tests.Fakes;

namespace Backend.Tests.Features.Identity.Endpoints.Users;

/// <summary>
/// Tests for the <see cref="UserBulkSetActiveEndpoint"/> covering the users it changes, the ones it skips and with which
/// code, the sessions it ends, its permission and the limits on what it accepts.
/// </summary>
public class UserBulkSetActiveTests(App app) : SessionRevocationTestsBase(app)
{
    /// <summary>
    /// Verifies that every user named is deactivated under a new security stamp and loses its sessions, and
    /// that a repeated identifier counts once.
    /// </summary>
    [Fact]
    public async Task Users_Are_Deactivated_And_Signed_Out()
    {
        var (tenantId, _, client) = await ArrangeAsync(Allow.User_Update);
        var first = await CreateTenantUserAsync(tenantId);
        var second = await CreateTenantUserAsync(tenantId);
        var untouched = await CreateTenantUserAsync(tenantId);
        var firstSession = await SessionForAsync(first.Username, tenantId);
        var otherFirstSession = await SessionForAsync(first.Username, tenantId);
        var secondSession = await SessionForAsync(second.Username, tenantId);
        var bystander = await SessionForAsync(untouched.Username, tenantId);
        var stamps = (await StoredAsync(first.Id, second.Id)).ToDictionary(user => user.Id, user => user.SecurityStamp);

        var (rsp, res) = await BulkAsync(client, false, first.Id, second.Id, first.Id);

        rsp.StatusCode.Should().Be(HttpStatusCode.OK);
        res.Succeeded.Should().Be(2, "the repeated identifier names one user");
        res.Skipped.Should().BeEmpty();
        var stored = await StoredAsync(first.Id, second.Id);
        stored.Should().HaveCount(2).And.OnlyContain(user => !user.IsActive && user.SecurityStamp != stamps[user.Id]);
        await AssertEndedAsync(firstSession);
        await AssertEndedAsync(otherFirstSession);
        await AssertEndedAsync(secondSession);
        await AssertAliveAsync(bystander);
    }

    /// <summary>
    /// Verifies that every user named is activated, under the security stamp it had, and that no session ends:
    /// neither one an inactive account still held nor that of an account that was active already.
    /// </summary>
    [Fact]
    public async Task Users_Are_Activated_And_No_Session_Ends()
    {
        var (tenantId, _, client) = await ArrangeAsync(Allow.User_Update);
        var first = await CreateTenantUserAsync(tenantId);
        var second = await CreateTenantUserAsync(tenantId);
        var alreadyActive = await CreateTenantUserAsync(tenantId);
        var firstSession = await SessionForAsync(first.Username, tenantId);
        var activeSession = await SessionForAsync(alreadyActive.Username, tenantId);
        await DeactivateDirectlyAsync(first.Id, second.Id);
        var before = await StoredAsync(first.Id, second.Id, alreadyActive.Id);

        var (rsp, res) = await BulkAsync(client, true, first.Id, second.Id, alreadyActive.Id);

        rsp.StatusCode.Should().Be(HttpStatusCode.OK);
        res.Succeeded.Should().Be(3, "an account already active is in the requested state");
        res.Skipped.Should().BeEmpty();
        var after = await StoredAsync(first.Id, second.Id, alreadyActive.Id);
        after.Should().OnlyContain(user => user.IsActive);
        after.Select(user => user.SecurityStamp).Should().Equal(before.Select(user => user.SecurityStamp));
        after.Single(user => user.Id == alreadyActive.Id).UpdatedAt
            .Should().Be(before.Single(user => user.Id == alreadyActive.Id).UpdatedAt, "an account already active is not written");
        await AssertAliveAsync(firstSession);
        await AssertAliveAsync(activeSession);
    }

    /// <summary>
    /// Verifies that deactivating an account that is inactive already succeeds without writing it, and ends a
    /// session it still holds.
    /// </summary>
    [Fact]
    public async Task An_Already_Inactive_User_Succeeds_Unwritten_And_Is_Signed_Out()
    {
        var (tenantId, _, client) = await ArrangeAsync(Allow.User_Update);
        var inactive = await CreateTenantUserAsync(tenantId);
        var session = await SessionForAsync(inactive.Username, tenantId);
        await DeactivateDirectlyAsync(inactive.Id);
        var before = (await StoredAsync(inactive.Id)).Single();

        var (rsp, res) = await BulkAsync(client, false, inactive.Id);

        rsp.StatusCode.Should().Be(HttpStatusCode.OK);
        res.Succeeded.Should().Be(1);
        res.Skipped.Should().BeEmpty();
        var after = (await StoredAsync(inactive.Id)).Single();
        after.IsActive.Should().BeFalse();
        (after.SecurityStamp, after.UpdatedAt).Should().Be((before.SecurityStamp, before.UpdatedAt), "nothing was written");
        await AssertEndedAsync(session);
    }

    /// <summary>
    /// Verifies that a deactivation whose session store was unreachable stores a job for the sessions it could not
    /// end, and that repeating it once the store is back ends them without waiting for that job.
    /// </summary>
    [Fact]
    public async Task Repeating_A_Deactivation_The_Session_Store_Failed_Ends_The_Sessions()
    {
        var (tenantId, _, client) = await ArrangeAsync(Allow.User_Update);
        var first = await CreateTenantUserAsync(tenantId);
        var second = await CreateTenantUserAsync(tenantId);
        var firstSession = await SessionForAsync(first.Username, tenantId);
        var secondSession = await SessionForAsync(second.Username, tenantId);
        var faults = Service<SessionStoreFaults>();
        faults.MakeUnrevocable(first.Id);

        var (failed, _) = await BulkAsync(client, false, first.Id, second.Id);

        failed.StatusCode.Should().Be(HttpStatusCode.OK, "the change is saved, and a job ends what is left");
        StoredRevocationJobs(first.Id.ToString()).Should().ContainSingle();
        (await StoredAsync(first.Id, second.Id)).Should().OnlyContain(user => !user.IsActive, "the change is saved before the sessions are ended");
        (await Service<ISessionStore>().GetAsync(SessionIdOf(firstSession), TestContext.Current.CancellationToken))
            .Should().NotBeNull("the store could not be reached to end it");

        faults.MakeRevocable(first.Id);
        var (repeated, res) = await BulkAsync(client, false, first.Id, second.Id);

        repeated.StatusCode.Should().Be(HttpStatusCode.OK);
        res.Succeeded.Should().Be(2);
        await AssertEndedAsync(firstSession);
        await AssertEndedAsync(secondSession);
    }

    /// <summary>
    /// Verifies that a request mixing users changes the ones it may, and skips the caller's own account, a
    /// system-created one, ones shared beyond the tenant and an unknown identifier with a code each, leaving them and their
    /// sessions as they were.
    /// </summary>
    [Fact]
    public async Task Users_That_May_Not_Be_Changed_Are_Skipped()
    {
        var (tenantId, caller, client) = await ArrangeAsync(Allow.User_Update);
        var allowed = await CreateTenantUserAsync(tenantId);
        var systemCreated = await CreateTenantUserAsync(tenantId);
        await MarkAsSystemCreatedAsync(systemCreated.Id);
        var otherTenant = await CreateTenantAsync();
        var shared = await CreateDualTenantMemberAsync(tenantId, otherTenant.Id);
        var platformRoleHolder = await CreateTenantUserAsync(tenantId);
        await UserService.AssignRoleAsync(platformRoleHolder.Id, await CreatePlatformRoleAsync());
        var sharedSession = await SessionForAsync(shared.Username, otherTenant.Id);
        var systemCreatedSession = await SessionForAsync(systemCreated.Username, tenantId);
        var callerSession = await SessionForAsync(caller.Username, tenantId);
        var unknownId = Guid.NewGuid();

        var (rsp, res) = await BulkAsync(client, false, systemCreated.Id, shared.Id, platformRoleHolder.Id, caller.Id, allowed.Id, unknownId);

        rsp.StatusCode.Should().Be(HttpStatusCode.OK);
        res.Succeeded.Should().Be(1);
        res.Skipped.Select(row => (row.Id, row.Code)).Should().Equal(
            (systemCreated.Id, ErrorCodes.SystemCreatedUserCannotBeUpdated.Value),
            (shared.Id, ErrorCodes.UserSharedAcrossTenants.Value),
            (platformRoleHolder.Id, ErrorCodes.UserSharedAcrossTenants.Value),
            (caller.Id, ErrorCodes.OwnAccountCannotBeChangedInBulk.Value),
            (unknownId, ErrorCodes.ReferencedRecordNotFound.Value));
        (await StoredAsync(allowed.Id)).Single().IsActive.Should().BeFalse();
        (await StoredAsync(systemCreated.Id, shared.Id, platformRoleHolder.Id, caller.Id)).Should().HaveCount(4).And.OnlyContain(user => user.IsActive);
        await AssertAliveAsync(systemCreatedSession);
        await AssertAliveAsync(callerSession);
        await AssertAliveAsync(sharedSession);
    }

    /// <summary>
    /// Verifies which reason is reported when several apply: the caller's own account before a system-created
    /// one, and a system-created one before a shared one.
    /// </summary>
    [Fact]
    public async Task The_First_Reason_That_Applies_Is_Reported()
    {
        var (tenantId, caller, client) = await ArrangeAsync(Allow.User_Update);
        await MarkAsSystemCreatedAsync(caller.Id);
        var shared = await CreateDualTenantMemberAsync(tenantId, (await CreateTenantAsync()).Id);
        await MarkAsSystemCreatedAsync(shared.Id);

        var (rsp, res) = await BulkAsync(client, false, caller.Id, shared.Id);

        rsp.StatusCode.Should().Be(HttpStatusCode.OK);
        res.Succeeded.Should().Be(0);
        res.Skipped.Select(row => row.Code).Should().Equal(
            ErrorCodes.OwnAccountCannotBeChangedInBulk.Value,
            ErrorCodes.SystemCreatedUserCannotBeUpdated.Value);
    }

    /// <summary>
    /// Verifies that another tenant's user and a platform account that is a member of this tenant are skipped
    /// exactly as an identifier that does not exist, and keep their state and sessions.
    /// </summary>
    [Fact]
    public async Task Users_Out_Of_Reach_Are_Skipped_As_Unknown()
    {
        var (tenantId, _, client) = await ArrangeAsync(Allow.User_Update);
        var otherTenant = await CreateTenantAsync();
        var stranger = await CreateTenantUserAsync(otherTenant.Id);
        var platformAccount = await CreateTenantUserAsync(tenantId);
        await MarkAsPlatformAccountAsync(platformAccount.Id);
        var strangerSession = await SessionForAsync(stranger.Username, otherTenant.Id);
        var platformSession = await SessionForAsync(platformAccount.Username, tenantId);
        Guid[] ids = [stranger.Id, platformAccount.Id, Guid.NewGuid()];

        var (rsp, res) = await BulkAsync(client, false, ids);

        rsp.StatusCode.Should().Be(HttpStatusCode.OK);
        res.Succeeded.Should().Be(0);
        res.Skipped.Select(row => row.Id).Should().Equal(ids);
        res.Skipped.Should().OnlyContain(row => row.Code == ErrorCodes.ReferencedRecordNotFound.Value);
        (await StoredAsync(stranger.Id, platformAccount.Id)).Should().HaveCount(2).And.OnlyContain(user => user.IsActive);
        await AssertAliveAsync(strangerSession);
        await AssertAliveAsync(platformSession);
    }

    /// <summary>
    /// Verifies that an account belonging to two tenants is deactivated from platform scope, which administers the
    /// platform's own accounts, and loses its sessions in every scope, while a tenant's user is unknown there.
    /// </summary>
    [Fact]
    public async Task A_Shared_Platform_Account_Is_Changed_From_Platform_Scope()
    {
        var tenantA = await CreateTenantAsync();
        var tenantB = await CreateTenantAsync();
        await CreateTenantAdministratorAsync(tenantA.Id);
        await CreateTenantAdministratorAsync(tenantB.Id);
        var shared = await CreateDualTenantMemberAsync(tenantA.Id, tenantB.Id);
        await MarkAsPlatformAccountAsync(shared.Id);
        await UserService.AssignRoleAsync(shared.Id, await CreatePlatformRoleAsync());
        var tenantUser = await CreateTenantUserAsync(tenantA.Id);
        var platformSession = await SessionForAsync(shared.Username);
        var inA = await SessionForAsync(shared.Username, tenantA.Id);
        var inB = await SessionForAsync(shared.Username, tenantB.Id);
        await SetPlatformAdminAuthTokenAsync();

        var (rsp, res) = await BulkAsync(Client, false, shared.Id, tenantUser.Id);

        rsp.StatusCode.Should().Be(HttpStatusCode.OK);
        res.Succeeded.Should().Be(1);
        res.Skipped.Should().ContainSingle(row => row.Id == tenantUser.Id && row.Code == ErrorCodes.ReferencedRecordNotFound.Value);
        (await StoredAsync(shared.Id)).Single().IsActive.Should().BeFalse();
        await AssertEndedAsync(platformSession);
        await AssertEndedAsync(inA);
        await AssertEndedAsync(inB);
    }

    /// <summary>
    /// Verifies that a caller holding only the other user permissions is refused with 403, and nothing changes.
    /// </summary>
    [Fact]
    public async Task Without_The_Permission_Is_Forbidden()
    {
        var (tenantId, _, client) = await ArrangeAsync(Allow.User_View, Allow.User_Create, Allow.User_Delete);
        var target = await CreateTenantUserAsync(tenantId);

        var (rsp, _) = await BulkAsync(client, false, target.Id);

        rsp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await StoredAsync(target.Id)).Should().ContainSingle().Which.IsActive.Should().BeTrue();
    }

    /// <summary>
    /// Verifies that a request leaving out the state is refused rather than read as a deactivation.
    /// </summary>
    [Fact]
    public async Task A_Missing_State_Is_Refused()
    {
        var (tenantId, _, client) = await ArrangeAsync(Allow.User_Update);
        var target = await CreateTenantUserAsync(tenantId);

        // The base request carries the identifiers alone, so the property is absent from the body.
        var (rsp, problem) = await client.POSTAsync<BulkRequestDto<Guid>, ProblemDetails>("api/users/bulk-set-active", new() { Ids = [target.Id] });

        rsp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        problem.Errors.Select(error => error.Name).Should().Equal("isActive");
        (await StoredAsync(target.Id)).Single().IsActive.Should().BeTrue();
    }

    /// <summary>
    /// Verifies that a missing or empty list, an empty identifier and more than 100 identifiers are refused -
    /// repeats counting towards the limit - and that exactly 100 are accepted.
    /// </summary>
    [Fact]
    public async Task Identifier_Limits()
    {
        var (_, _, client) = await ArrangeAsync(Allow.User_Update);
        var repeated = Guid.NewGuid();
        List<Guid>?[] refused =
        [
            null,
            [],
            [Guid.NewGuid(), Guid.Empty],
            [.. Enumerable.Range(0, BulkRequestDto<Guid>.MaxIds + 1).Select(_ => Guid.NewGuid())],
            [.. Enumerable.Repeat(repeated, BulkRequestDto<Guid>.MaxIds + 1)]
        ];

        foreach (var ids in refused)
        {
            var (rsp, problem) = await client.POSTAsync<UserBulkSetActiveEndpoint, UserBulkSetActiveRequest, ProblemDetails>(new() { Ids = ids!, IsActive = true });

            rsp.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            problem.Errors.Select(error => error.Name).Should().Equal("ids");
        }

        var (acceptedRsp, accepted) = await BulkAsync(client, false, [.. Enumerable.Range(0, BulkRequestDto<Guid>.MaxIds).Select(_ => Guid.NewGuid())]);

        acceptedRsp.StatusCode.Should().Be(HttpStatusCode.OK);
        accepted.Succeeded.Should().Be(0);
        accepted.Skipped.Should().HaveCount(BulkRequestDto<Guid>.MaxIds);
    }

    /// <summary>
    /// Verifies that unauthenticated requests return 401 Unauthorized.
    /// </summary>
    [Fact]
    public async Task Unauthenticated()
    {
        ClearAuthToken();

        var (rsp, _) = await BulkAsync(Client, false, Guid.NewGuid());

        rsp.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    /// <summary>
    /// Creates a tenant, a caller in it holding exactly the permissions named, and a client signed in as it.
    /// </summary>
    private async Task<(Guid TenantId, User Caller, HttpClient Client)> ArrangeAsync(params string[] permissions)
    {
        var tenant = await CreateTenantAsync();
        var caller = await CreateTenantUserAsync(tenant.Id, await CreateTenantRoleAsync(tenant.Id, permissions));

        return (tenant.Id, caller, await ClientForAsync(caller.Username, tenant.Id));
    }

    /// <summary>Reads the accounts named that still exist, as stored, ordered by identifier.</summary>
    private async Task<List<User>> StoredAsync(params Guid[] ids)
        => await DbContext.Users
            .AsNoTracking()
            .Where(user => ids.Contains(user.Id))
            .OrderBy(user => user.Id)
            .ToListAsync(TestContext.Current.CancellationToken);

    /// <summary>Marks an account the test created as system-created, which no endpoint can do.</summary>
    private async Task MarkAsSystemCreatedAsync(Guid userId)
        => await DbContext.Users
            .Where(user => user.Id == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.SystemCreated, true), TestContext.Current.CancellationToken);

    /// <summary>Deactivates accounts straight in the database, which ends no session of theirs.</summary>
    private async Task DeactivateDirectlyAsync(params Guid[] ids)
        => await DbContext.Users
            .Where(user => ids.Contains(user.Id))
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.IsActive, false), TestContext.Current.CancellationToken);

    /// <summary>Sends the bulk request through a caller's own client.</summary>
    private static async Task<TestResult<UserBulkSetActiveResponse>> BulkAsync(HttpClient client, bool isActive, params Guid[] ids)
        => await client.POSTAsync<UserBulkSetActiveEndpoint, UserBulkSetActiveRequest, UserBulkSetActiveResponse>(new() { Ids = [.. ids], IsActive = isActive });
}
