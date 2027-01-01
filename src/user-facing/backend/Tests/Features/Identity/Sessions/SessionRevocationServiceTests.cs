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
        var roleId = await CreateRoleAsync(Allow.Role_View);
        var account = await CreateUserAsync(roleId);
        var session = await SessionForAsync(account.Username);
        var cancellationToken = TestContext.Current.CancellationToken;

        await using (var transaction = await DbContext.Database.BeginTransactionAsync(cancellationToken))
        {
            Func<Task>[] calls =
            [
                () => Revocation.RevokeUserAsync(account.Id, cancellationToken),
                () => Revocation.RevokeUsersAsync([account.Id], cancellationToken),
                () => Revocation.RevokeUserExceptAsync(account.Id, "another-session", cancellationToken),
                () => Revocation.RevokeRoleHoldersAsync(roleId, cancellationToken),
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
    /// Verifies revoking an account ends every session it holds, and no other account's.
    /// </summary>
    [Fact]
    public async Task RevokeUser_Ends_Every_Session_Of_The_Account()
    {
        var dual = await CreateUserAsync();
        var here = await SessionForAsync(dual.Username);
        var there = await SessionForAsync(dual.Username);
        var bystander = await SessionForAsync((await CreateUserAsync()).Username);

        await Revocation.RevokeUserAsync(dual.Id, TestContext.Current.CancellationToken);

        await AssertEndedAsync(here);
        await AssertEndedAsync(there);
        await AssertAliveAsync(bystander);
    }

    /// <summary>
    /// Verifies revoking a role's holders ends every session of each, whether the role is live or deleted, and
    /// leaves an account of another role working.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RevokeRoleHolders_Ends_Every_Session_Of_Each_Holder(bool deleted)
    {
        var roleId = await CreateRoleAsync(Allow.Role_View);
        var first = await CreateUserAsync(roleId);
        var second = await CreateUserAsync(roleId);
        var firstHere = await SessionForAsync(first.Username);
        var firstThere = await SessionForAsync(first.Username);
        var secondSession = await SessionForAsync(second.Username);
        var bystander = await SessionForAsync((await CreateUserAsync(await CreateRoleAsync(Allow.User_View))).Username);
        if (deleted)
        {
            await DeleteRoleAsync(roleId);
        }

        await Revocation.RevokeRoleHoldersAsync(roleId, TestContext.Current.CancellationToken);

        await AssertEndedAsync(firstHere);
        await AssertEndedAsync(firstThere);
        await AssertEndedAsync(secondSession);
        await AssertAliveAsync(bystander);
    }

    /// <summary>
    /// Verifies the holders are read when the operation runs: the job an outage stored also ends the session of an
    /// account given the role after the job was stored.
    /// </summary>
    [Fact]
    public async Task RevokeRoleHolders_Stored_By_An_Outage_Reads_The_Holders_When_It_Runs()
    {
        var roleId = await CreateRoleAsync(Allow.Role_View);
        var holder = await CreateUserAsync(roleId);
        var later = await CreateUserAsync();
        var holderSession = await SessionForAsync(holder.Username);
        var laterSession = await SessionForAsync(later.Username);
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
        var account = await CreateUserAsync();
        var kept = await SessionForAsync(account.Username);
        var other = await SessionForAsync(account.Username);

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
        var account = await CreateUserAsync();
        var kept = await SessionForAsync(account.Username);
        var other = await SessionForAsync(account.Username);
        var otherSessionId = SessionIdOf(other);
        await DbContext.AuthTokens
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
        var first = await CreateUserAsync();
        var second = await CreateUserAsync();
        var firstSession = await SessionForAsync(first.Username);
        var secondSession = await SessionForAsync(second.Username);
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

    /// <summary>Deletes a role as the role screen does, which ends no session by itself.</summary>
    private async Task DeleteRoleAsync(Guid roleId)
    {
        // As a request of its own, which has loaded no assignment: EF would delete the ones it tracks with the role.
        DbContext.ChangeTracker.Clear();
        DbContext.Roles.Remove(await DbContext.Roles.SingleAsync(role => role.Id == roleId, TestContext.Current.CancellationToken));
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Gives an account a role beside the ones it holds, which ends no session by itself.</summary>
    private async Task AssignRoleAsync(Guid userId, Guid roleId)
    {
        DbContext.UserRoles.Add(new UserRole { UserId = userId, RoleId = roleId });
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }
}
