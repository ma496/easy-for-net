using System.Net.Http.Json;
using Backend.Features.Audit.Core;
using Backend.Features.Audit.Core.Entities;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Endpoints.Account;
using Backend.Tests.Fakes;
using static Backend.Tests.Features.Audit.AuditEntries;
using TokenRequest = Backend.Features.Identity.Endpoints.Account.TokenRequest;

namespace Backend.Tests.Features.Audit;

/// <summary>
/// Tests how lockouts are recorded, and that recording does not tell an account that exists from one that
/// does not. They run on <see cref="RateLimitedApp"/>, whose host has the lockout on and whose tests run alone.
/// </summary>
public class LockoutEventTests(RateLimitedApp app) : RateLimitedAppTestsBase(app)
{
    private const string WrongPassword = "Wrong#12345";

    [Fact]
    public async Task A_Burst_Of_Wrong_Passwords_Records_One_Lockout()
    {
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);

        await Task.WhenAll(Enumerable.Range(0, RateLimitedApp.LockoutThreshold * 3).Select(_ => SignInAsync(account.Username, WrongPassword)));

        var entries = await EntriesOfAsync<User>(DbContext, account.Id);
        entries.Count(entry => entry.Action == AuditAction.SignInFailed).Should().Be(RateLimitedApp.LockoutThreshold,
            "an attempt refused because of the lockout is not recorded");
        var lockout = entries.Should().ContainSingle(entry => entry.Action == AuditAction.LockedOut).Subject;
        lockout.EntityName.Should().Be(account.Username);
        lockout.ActorId.Should().BeNull();
        entries.Should().HaveCount(RateLimitedApp.LockoutThreshold + 1);
    }

    [Fact]
    public async Task Attempts_During_A_Lockout_Add_Nothing()
    {
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
        await WrongPasswordsAsync(account.Username, RateLimitedApp.LockoutThreshold);
        var before = await EntriesOfAsync<User>(DbContext, account.Id);

        (await SignInAsync(account.Username, WrongPassword)).Should().Be(HttpStatusCode.TooManyRequests);
        (await SignInAsync(account.Username, TestUsers.DefaultPassword)).Should().Be(HttpStatusCode.TooManyRequests);

        before.Select(entry => entry.Action).Should().Equal(
            [.. Enumerable.Repeat(AuditAction.SignInFailed, RateLimitedApp.LockoutThreshold), AuditAction.LockedOut]);
        (await EntriesOfAsync<User>(DbContext, account.Id)).Should().HaveCount(before.Count);
    }

    /// <summary>
    /// Verifies the lockout caused by an attempt that finds the threshold already reached by others still
    /// being verified: it is refused without its password being looked at, and only the lockout is recorded.
    /// </summary>
    [Fact]
    public async Task An_Attempt_Past_The_Threshold_Records_The_Lockout_It_Causes()
    {
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
        await CountFailuresAsync(account.Id, RateLimitedApp.LockoutThreshold);

        (await SignInAsync(account.Username, TestUsers.DefaultPassword)).Should().Be(HttpStatusCode.TooManyRequests);
        (await SignInAsync(account.Username, TestUsers.DefaultPassword)).Should().Be(HttpStatusCode.TooManyRequests);

        var entry = (await EntriesOfAsync<User>(DbContext, account.Id)).Should().ContainSingle().Subject;
        entry.Action.Should().Be(AuditAction.LockedOut);
        entry.EntityName.Should().Be(account.Username);
        entry.ActorId.Should().BeNull();
        ReasonOf(entry).Should().BeNull();
    }

    /// <summary>
    /// Verifies that a lockout is in the log of the tenant that was named only for its own member, whichever
    /// attempt caused it: the wrong password that reaches the threshold, or one past it.
    /// </summary>
    [Fact]
    public async Task A_Lockout_Reaches_A_Tenant_Only_For_Its_Own_Member()
    {
        var tenant = await CreateTenantAsync();
        foreach (var failures in new[] { RateLimitedApp.LockoutThreshold - 1, RateLimitedApp.LockoutThreshold })
        {
            var member = await CreateTenantUserAsync(tenant.Id);
            var stranger = await CreateAccountWithoutMembershipAsync();
            var platformMember = await CreateTenantUserAsync(tenant.Id);
            await MarkAsPlatformAccountAsync(platformMember.Id);

            foreach (var (account, logTenantId) in new[] { (member, (Guid?)tenant.Id), (stranger, null), (platformMember, null) })
            {
                await CountFailuresAsync(account.Id, failures);
                await SignInAsync(account.Username, WrongPassword, tenant.Identifier);

                (await EntriesOfAsync<User>(DbContext, account.Id)).Should()
                    .ContainSingle(entry => entry.Action == AuditAction.LockedOut).Which.TenantId.Should().Be(logTenantId);
            }
        }
    }

    [Fact]
    public async Task A_Client_That_Hangs_Up_Does_Not_Lose_The_Lockout_It_Caused()
    {
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
        await WrongPasswordsAsync(account.Username, RateLimitedApp.LockoutThreshold - 1);
        using var hangUp = new CancellationTokenSource();
        Service<AuditWriteFaults>().BeforeNext(account.Id, AuditAction.SignInFailed, hangUp.Cancel);

        await FluentActions.Awaiting(() => Client.PostAsJsonAsync("api/account/token", new { account.Username, Password = WrongPassword }, hangUp.Token))
            .Should().ThrowAsync<OperationCanceledException>();

        var entries = new List<AuditLog>();
        for (var attempt = 0; attempt < 100 && entries.Count <= RateLimitedApp.LockoutThreshold; attempt++)
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
            entries = await EntriesOfAsync<User>(DbContext, account.Id);
        }

        entries.Select(entry => entry.Action).Should().Equal(
            [.. Enumerable.Repeat(AuditAction.SignInFailed, RateLimitedApp.LockoutThreshold), AuditAction.LockedOut]);
    }

    /// <summary>
    /// Verifies that recording a refused sign-in sends the database the same statements whether or not the
    /// account exists, so that its time gives nothing away.
    /// </summary>
    [Fact]
    public async Task A_Known_And_An_Unknown_Account_Cost_The_Same_Statements()
    {
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
        var platform = await CreateTenantUserAsync(tenant.Id);
        await MarkAsPlatformAccountAsync(platform.Id);
        var unknown = $"nobody{Guid.NewGuid():N}"[..30];
        await StatementsOfAsync(unknown, tenant.Identifier);

        var expected = await StatementsOfAsync(unknown, tenant.Identifier);

        expected.Should().ContainSingle(statement => statement.Contains("INSERT INTO audit.\"AuditLogs\""));
        (await StatementsOfAsync(account.Username, tenant.Identifier)).Should().Equal(expected);
        (await StatementsOfAsync(platform.Username, tenant.Identifier)).Should().Equal(expected);
    }

    /// <summary>
    /// The statements a wrong password sends, without the read of the count that only an existing account's
    /// lockout makes.
    /// </summary>
    private async Task<List<string>> StatementsOfAsync(string username, string tenantIdentifier)
    {
        var commands = await Service<DbCommandCounter>().CommandsOfAsync(async () =>
            (await SignInAsync(username, WrongPassword, tenantIdentifier)).Should().Be(HttpStatusCode.BadRequest));
        return commands
            .Where(command => !(command.StartsWith("SELECT u.\"AccessFailedCount\", u.\"ConsecutiveLockouts\"")))
            .ToList();
    }

    /// <summary>Stands in for wrong passwords already counted, without sending them.</summary>
    private Task CountFailuresAsync(Guid userId, int count)
        => DbContext.Users.Where(user => user.Id == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.AccessFailedCount, count), TestContext.Current.CancellationToken);

    private async Task WrongPasswordsAsync(string username, int count)
    {
        for (var attempt = 0; attempt < count; attempt++)
        {
            (await SignInAsync(username, WrongPassword)).Should().Be(HttpStatusCode.BadRequest);
        }
    }

    private async Task<HttpStatusCode> SignInAsync(string username, string password, string? tenantIdentifier = null)
        => (await Client.POSTAsync<TokenEndpoint, TokenRequest, ProblemDetails>(
            new() { Username = username, Password = password, TenantIdentifier = tenantIdentifier })).Response.StatusCode;
}
