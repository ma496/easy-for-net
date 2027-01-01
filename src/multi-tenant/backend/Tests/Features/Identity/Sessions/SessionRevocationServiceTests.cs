using Backend.Exceptions;
using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Core.Sessions;
using Backend.Tests.Fakes;
using Hangfire;
using Hangfire.Common;
using Microsoft.Extensions.Options;

namespace Backend.Tests.Features.Identity.Sessions;

/// <summary>
/// Tests for <see cref="ISessionRevocationService"/> itself: what each member ends, what it leaves, and that
/// it refuses to run inside an open transaction.
/// </summary>
public class SessionRevocationServiceTests(App app) : SessionRevocationTestsBase(app)
{
    private ISessionRevocationService Revocation => Service<ISessionRevocationService>();

    /// <summary>
    /// Verifies every member refuses to run while a transaction is open on the scope's context, and that after
    /// the rollback the sessions it would have ended still work - a revocation cannot be undone, a change can.
    /// </summary>
    [Fact]
    public async Task An_Open_Transaction_Is_Refused_And_Nothing_Is_Revoked()
    {
        var tenant = await CreateTenantAsync();
        var roleId = await CreateTenantRoleAsync(tenant.Id, Allow.Role_View);
        var account = await CreateTenantUserAsync(tenant.Id, roleId);
        var session = await SessionForAsync(account.Username, tenant.Id);
        var cancellationToken = TestContext.Current.CancellationToken;

        await using (var transaction = await DbContext.Database.BeginTransactionAsync(cancellationToken))
        {
            Func<Task>[] calls =
            [
                () => Revocation.RevokeUserAsync(account.Id, cancellationToken),
                () => Revocation.RevokeUsersAsync([account.Id], cancellationToken),
                () => Revocation.RevokeUserInScopeAsync(account.Id, tenant.Id, cancellationToken),
                () => Revocation.RevokeTenantAsync(tenant.Id, cancellationToken),
                () => Revocation.RevokeUsersInScopeAsync([account.Id], tenant.Id, cancellationToken),
                () => Revocation.RevokeUserExceptAsync(account.Id, "another-session", cancellationToken),
                () => Revocation.RevokeRoleHoldersAsync(roleId, cancellationToken),
                () => Revocation.RevokeTenantsAsync([tenant.Id], cancellationToken),
                () => Revocation.RevokeNowOrLaterAsync(service => service.RevokeUserAsync(account.Id, CancellationToken.None)),
            ];

            foreach (var call in calls)
            {
                await call.Should().ThrowAsync<InvalidOperationException>();
            }

            await transaction.RollbackAsync(cancellationToken);
        }

        await AssertAliveAsync(session);
    }

    /// <summary>
    /// Verifies revoking an account ends every session it holds, in every tenant, and no other account's.
    /// </summary>
    [Fact]
    public async Task RevokeUser_Ends_Every_Session_Of_The_Account()
    {
        var tenant = await CreateTenantAsync();
        var otherTenant = await CreateTenantAsync();
        var dual = await CreateDualTenantMemberAsync(tenant.Id, otherTenant.Id);
        var here = await SessionForAsync(dual.Username, tenant.Id);
        var there = await SessionForAsync(dual.Username, otherTenant.Id);
        var bystander = await SessionForAsync((await CreateTenantUserAsync(tenant.Id)).Username, tenant.Id);

        await Revocation.RevokeUserAsync(dual.Id, TestContext.Current.CancellationToken);

        await AssertEndedAsync(here);
        await AssertEndedAsync(there);
        await AssertAliveAsync(bystander);
    }

    /// <summary>
    /// Verifies revoking an account in one tenant ends its sessions there and leaves its session in another.
    /// </summary>
    [Fact]
    public async Task RevokeUserInScope_Leaves_The_Accounts_Sessions_In_Other_Tenants()
    {
        var tenant = await CreateTenantAsync();
        var otherTenant = await CreateTenantAsync();
        var dual = await CreateDualTenantMemberAsync(tenant.Id, otherTenant.Id);
        var here = await SessionForAsync(dual.Username, tenant.Id);
        var there = await SessionForAsync(dual.Username, otherTenant.Id);

        await Revocation.RevokeUserInScopeAsync(dual.Id, tenant.Id, TestContext.Current.CancellationToken);

        await AssertEndedAsync(here);
        await AssertAliveAsync(there);
    }

    /// <summary>
    /// Verifies platform scope (a null tenant) ends the account's session acting in no tenant and leaves the
    /// one it holds inside a tenant it is a member of.
    /// </summary>
    [Fact]
    public async Task RevokeUserInScope_With_No_Tenant_Ends_Only_The_Platform_Scope_Sessions()
    {
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
        await MarkAsPlatformAccountAsync(account.Id);
        var platformSession = await SessionForAsync(account.Username);
        var tenantSession = await SessionForAsync(account.Username, tenant.Id);

        await Revocation.RevokeUserInScopeAsync(account.Id, null, TestContext.Current.CancellationToken);

        await AssertEndedAsync(platformSession);
        await AssertAliveAsync(tenantSession);
    }

    /// <summary>
    /// Verifies a scope's revocation ends a session whose refresh-token row is already gone, in a tenant and in
    /// platform scope alike.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RevokeUserInScope_Ends_A_Session_Without_A_Row(bool platformScope)
    {
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
        await MarkAsPlatformAccountAsync(account.Id);
        Guid? scope = platformScope ? null : tenant.Id;
        var session = await SessionForAsync(account.Username, scope);
        await DbContext.AuthTokens.AcrossAllTenants()
            .Where(row => row.UserId == account.Id)
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);

        await Revocation.RevokeUserInScopeAsync(account.Id, scope, TestContext.Current.CancellationToken);

        await AssertEndedAsync(session);
    }

    /// <summary>
    /// Verifies revoking a tenant ends every session acting in it, whoever holds it, and none in another tenant.
    /// </summary>
    [Fact]
    public async Task RevokeTenant_Ends_Every_Session_Acting_In_The_Tenant()
    {
        var tenant = await CreateTenantAsync();
        var otherTenant = await CreateTenantAsync();
        var member = await CreateTenantUserAsync(tenant.Id);
        var dual = await CreateDualTenantMemberAsync(tenant.Id, otherTenant.Id);
        var memberSession = await SessionForAsync(member.Username, tenant.Id);
        var dualHere = await SessionForAsync(dual.Username, tenant.Id);
        var dualThere = await SessionForAsync(dual.Username, otherTenant.Id);
        var otherMember = await SessionForAsync((await CreateTenantUserAsync(otherTenant.Id)).Username, otherTenant.Id);

        await Revocation.RevokeTenantAsync(tenant.Id, TestContext.Current.CancellationToken);

        await AssertEndedAsync(memberSession);
        await AssertEndedAsync(dualHere);
        await AssertAliveAsync(dualThere);
        await AssertAliveAsync(otherMember);
    }

    /// <summary>
    /// Verifies revoking several accounts in a scope ends theirs and leaves an account not named.
    /// </summary>
    [Fact]
    public async Task RevokeUsersInScope_Ends_The_Named_Accounts_Sessions()
    {
        var tenant = await CreateTenantAsync();
        var first = await CreateTenantUserAsync(tenant.Id);
        var second = await CreateTenantUserAsync(tenant.Id);
        var firstSession = await SessionForAsync(first.Username, tenant.Id);
        var secondSession = await SessionForAsync(second.Username, tenant.Id);
        var bystander = await SessionForAsync((await CreateTenantUserAsync(tenant.Id)).Username, tenant.Id);

        await Revocation.RevokeUsersInScopeAsync([first.Id, second.Id], tenant.Id, TestContext.Current.CancellationToken);

        await AssertEndedAsync(firstSession);
        await AssertEndedAsync(secondSession);
        await AssertAliveAsync(bystander);
    }

    /// <summary>
    /// Verifies revoking a role's holders ends their sessions in the role's tenant, whether the role is live or
    /// deleted, and leaves a holder's session in another tenant and an account of another role working.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RevokeRoleHolders_Ends_The_Holders_Sessions_In_The_Roles_Tenant(bool deleted)
    {
        var tenant = await CreateTenantAsync();
        var otherTenant = await CreateTenantAsync();
        var roleId = await CreateTenantRoleAsync(tenant.Id, Allow.Role_View);
        var holder = await CreateTenantUserAsync(tenant.Id, roleId);
        var dual = await CreateDualTenantMemberAsync(tenant.Id, otherTenant.Id);
        await TenantAuthorizationService.ReplaceTenantRoleAssignmentsAsync(tenant.Id, dual.Id, [roleId], TestContext.Current.CancellationToken);
        var otherRoleUser = await CreateTenantUserAsync(tenant.Id, await CreateTenantRoleAsync(tenant.Id, Allow.User_View));
        var holderSession = await SessionForAsync(holder.Username, tenant.Id);
        var dualHere = await SessionForAsync(dual.Username, tenant.Id);
        var dualThere = await SessionForAsync(dual.Username, otherTenant.Id);
        var bystander = await SessionForAsync(otherRoleUser.Username, tenant.Id);
        if (deleted)
        {
            await DeleteRoleAsync(roleId);
        }

        await Revocation.RevokeRoleHoldersAsync(roleId, TestContext.Current.CancellationToken);

        await AssertEndedAsync(holderSession);
        await AssertEndedAsync(dualHere);
        await AssertAliveAsync(dualThere);
        await AssertAliveAsync(bystander);
    }

    /// <summary>
    /// Verifies revoking the holders of a platform role ends their sessions acting in no tenant and leaves the ones
    /// they hold inside a tenant.
    /// </summary>
    [Fact]
    public async Task RevokeRoleHolders_Of_A_Platform_Role_Ends_Only_The_Platform_Scope_Sessions()
    {
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
        await MarkAsPlatformAccountAsync(account.Id);
        var roleId = await CreatePlatformRoleAsync();
        await AssignRoleAsync(account.Id, roleId);
        var platformSession = await SessionForAsync(account.Username);
        var tenantSession = await SessionForAsync(account.Username, tenant.Id);

        await Revocation.RevokeRoleHoldersAsync(roleId, TestContext.Current.CancellationToken);

        await AssertEndedAsync(platformSession);
        await AssertAliveAsync(tenantSession);
    }

    /// <summary>
    /// Verifies the holders are read when the operation runs: the job an outage stored also ends the session of an
    /// account given the role after the job was stored.
    /// </summary>
    [Fact]
    public async Task RevokeRoleHolders_Stored_By_An_Outage_Reads_The_Holders_When_It_Runs()
    {
        var tenant = await CreateTenantAsync();
        var roleId = await CreateTenantRoleAsync(tenant.Id, Allow.Role_View);
        var holder = await CreateTenantUserAsync(tenant.Id, roleId);
        var later = await CreateTenantUserAsync(tenant.Id);
        var holderSession = await SessionForAsync(holder.Username, tenant.Id);
        var laterSession = await SessionForAsync(later.Username, tenant.Id);
        var faults = Service<SessionStoreFaults>();
        faults.MakeUnrevocable(holder.Id);

        await Revocation.RevokeNowOrLaterAsync(service => service.RevokeRoleHoldersAsync(roleId, CancellationToken.None));

        var job = StoredRevocationJobs(roleId.ToString()).Should().ContainSingle().Subject;
        await AssignRoleAsync(later.Id, roleId);
        faults.MakeRevocable(holder.Id);
        await AccountMailJobs.RunAsync(App.Services, job);

        await AssertEndedAsync(holderSession);
        await AssertEndedAsync(laterSession);
    }

    /// <summary>
    /// Verifies revoking all but one session ends the account's other sessions and keeps the named one.
    /// </summary>
    [Fact]
    public async Task RevokeUserExcept_Keeps_The_Named_Session()
    {
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
        var kept = await SessionForAsync(account.Username, tenant.Id);
        var other = await SessionForAsync(account.Username, tenant.Id);

        await Revocation.RevokeUserExceptAsync(account.Id, SessionIdOf(kept), TestContext.Current.CancellationToken);

        await AssertEndedAsync(other);
        await AssertAliveAsync(kept);
    }

    /// <summary>
    /// Verifies revoking all but one session also ends one whose refresh-token row is already gone.
    /// </summary>
    [Fact]
    public async Task RevokeUserExcept_Ends_A_Session_Without_A_Row()
    {
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
        var kept = await SessionForAsync(account.Username, tenant.Id);
        var other = await SessionForAsync(account.Username, tenant.Id);
        var otherSessionId = SessionIdOf(other);
        await DbContext.AuthTokens.AcrossAllTenants()
            .Where(row => row.SessionId == otherSessionId)
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken);

        await Revocation.RevokeUserExceptAsync(account.Id, SessionIdOf(kept), TestContext.Current.CancellationToken);

        await AssertEndedAsync(other);
        await AssertAliveAsync(kept);
    }

    /// <summary>
    /// Verifies a store outage at the first of several accounts surfaces, and still leaves none of them able to
    /// renew: every refresh-token row is deleted before the first session is.
    /// </summary>
    [Fact]
    public async Task RevokeUsers_Leaves_Nothing_Renewable_When_The_Store_Fails_Part_Way()
    {
        var tenant = await CreateTenantAsync();
        var first = await CreateTenantUserAsync(tenant.Id);
        var second = await CreateTenantUserAsync(tenant.Id);
        var firstSession = await SessionForAsync(first.Username, tenant.Id);
        var secondSession = await SessionForAsync(second.Username, tenant.Id);
        Service<SessionStoreFaults>().MakeUnrevocable(first.Id);

        var revoke = () => Revocation.RevokeUsersAsync([first.Id, second.Id], TestContext.Current.CancellationToken);

        await revoke.Should().ThrowAsync<SessionStoreUnavailableException>();
        (await RefreshStatusAsync(firstSession)).Should().Be(HttpStatusCode.Unauthorized);
        (await RefreshStatusAsync(secondSession)).Should().Be(HttpStatusCode.Unauthorized);
    }

    /// <summary>
    /// Verifies that every member is retried, when it is stored as a job, for longer than an access token lasts, so
    /// an outage of that length leaves no session working. The policy is asked of Hangfire, which also holds the
    /// shorter one every other job gets.
    /// </summary>
    [Fact]
    public void Every_Job_Is_Retried_For_Longer_Than_An_Access_Token_Lasts()
    {
        var accessTokenValidity = TimeSpan.FromMinutes(Service<IOptions<AuthSetting>>().Value.AccessTokenValidity);

        // The one member that stores the others rather than being stored.
        var stored = typeof(ISessionRevocationService).GetMethods()
            .Where(member => member.Name != nameof(ISessionRevocationService.RevokeNowOrLaterAsync));
        foreach (var member in stored)
        {
            var job = new Job(typeof(ISessionRevocationService), member, new object?[member.GetParameters().Length]);
            var retry = JobFilterProviders.Providers.GetFilters(job)
                .Select(filter => filter.Instance).OfType<AutomaticRetryAttribute>()
                .Should().ContainSingle(member.Name).Which;

            var delays = Enumerable.Range(0, retry.Attempts).Select(attempt => retry.DelaysInSeconds[Math.Min(attempt, retry.DelaysInSeconds.Length - 1)]);

            TimeSpan.FromSeconds(delays.Sum()).Should().BeGreaterThan(accessTokenValidity, member.Name);
        }
    }

    /// <summary>
    /// Verifies that the sessions of platform scope, which the store cannot look up by scope, are still ended after
    /// an outage: their rows are gone by then, so the stored job carries their identifiers.
    /// </summary>
    [Fact]
    public async Task Platform_Scope_Sessions_Are_Ended_By_Their_Identifiers_After_An_Outage()
    {
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
        await MarkAsPlatformAccountAsync(account.Id);
        var platformSession = await SessionForAsync(account.Username);
        var tenantSession = await SessionForAsync(account.Username, tenant.Id);
        var sessionId = SessionIdOf(platformSession);
        var faults = Service<SessionStoreFaults>();
        faults.MakeUnreachable(sessionId);

        await Revocation.RevokeNowOrLaterAsync(service => service.RevokeUserInScopeAsync(account.Id, null, CancellationToken.None));

        faults.MakeReachable(sessionId);
        (await SessionStore.GetAsync(sessionId, TestContext.Current.CancellationToken)).Should().NotBeNull("the store could not be reached to end it");
        foreach (var job in StoredRevocationJobs(account.Id.ToString(), sessionId))
        {
            await AccountMailJobs.RunAsync(App.Services, job);
        }

        await AssertEndedAsync(platformSession);
        await AssertAliveAsync(tenantSession);
    }

    /// <summary>Deletes a role as the role screen does, which ends no session by itself.</summary>
    private async Task DeleteRoleAsync(Guid roleId)
    {
        // As a request of its own, which has loaded no assignment: EF would delete the ones it tracks with the role.
        DbContext.ChangeTracker.Clear();
        DbContext.Roles.Remove(await DbContext.Roles.AcrossAllTenants().SingleAsync(role => role.Id == roleId, TestContext.Current.CancellationToken));
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Gives an account a role beside the ones it holds, which ends no session by itself.</summary>
    private async Task AssignRoleAsync(Guid userId, Guid roleId)
    {
        DbContext.UserRoles.Add(new UserRole { UserId = userId, RoleId = roleId });
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }
}
