using System.Text.Json.Nodes;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Core.Sessions;
using Backend.Features.Identity.Endpoints.Account;
using Backend.Features.Tenancy.Core;
using Backend.Features.Tenancy.Endpoints.Tenants;
using Backend.Tests.Fakes;

namespace Backend.Tests.Features.Identity.Sessions;

/// <summary>
/// Tests for what becomes of the session a renewal or a tenant switch replaces: ended when the new one stands
/// and when a renewal is refused, left alone when a switch is refused, and never joined by a second session
/// when the store fails in between.
/// </summary>
public class SessionReplacementTests(App app) : SessionRevocationTestsBase(app)
{
    private const string RefreshRoute = "api/account/refresh-token";

    /// <summary>The reasons an account is refused a renewal although its refresh token is good.</summary>
    public enum Refusal
    {
        EmailNotVerified,
        AccountInactive,
        StampChanged,
    }

    /// <summary>
    /// Verifies a renewal ends the session it replaces: the old access token stops working at once, the spent
    /// refresh token is refused, and the new pair works.
    /// </summary>
    [Fact]
    public async Task A_Renewal_Ends_The_Session_It_Replaces()
    {
        var tenant = await CreateTenantAsync();
        var session = await SessionForAsync((await CreateTenantUserAsync(tenant.Id)).Username, tenant.Id);

        var (response, renewed) = await RenewAsync(new() { UserId = session.UserId.ToString(), RefreshToken = session.RefreshToken });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await AssertEndedAsync(session);
        await AssertAliveAsync(SessionOf(renewed));
    }

    /// <summary>
    /// Verifies a renewal finds its refresh token in the cookie alone, answers the pair sign-in does and sets
    /// each cookie once.
    /// </summary>
    [Fact]
    public async Task A_Renewal_Reads_The_Cookie_And_Sets_Each_Cookie_Once()
    {
        var tenant = await CreateTenantAsync();
        var session = await SessionForAsync((await CreateTenantUserAsync(tenant.Id)).Username, tenant.Id);
        var browser = App.CreateClient(new ClientOptions { HandleCookies = false });
        browser.DefaultRequestHeaders.Add("Cookie", $"refreshToken={Uri.EscapeDataString($"{session.UserId}:{session.RefreshToken}")}");

        var (response, renewed) = await browser.POSTAsync<FastEndpoints.Security.TokenRequest, TokenResponse>(RefreshRoute, new());

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!.AsObject();
        body.Select(property => property.Key).Should().BeEquivalentTo(["userId", "accessToken", "refreshToken"]);
        var cookies = response.Headers.GetValues("Set-Cookie").Select(header => header.Split(';')[0]).ToList();
        cookies.Should().HaveCount(2);
        cookies.Should().Contain($"refreshToken={Uri.EscapeDataString($"{renewed.UserId}:{renewed.RefreshToken}")}");
    }

    /// <summary>
    /// Verifies a renewal accepts a cookie holding the refresh token alone: the account is the signed-in caller's.
    /// </summary>
    [Fact]
    public async Task A_Renewal_Takes_The_Account_From_The_Session_When_The_Cookie_Names_None()
    {
        var tenant = await CreateTenantAsync();
        var session = await SessionForAsync((await CreateTenantUserAsync(tenant.Id)).Username, tenant.Id);
        session.Client.DefaultRequestHeaders.Add("Cookie", $"refreshToken={session.RefreshToken}");

        var (response, renewed) = await session.Client.POSTAsync<FastEndpoints.Security.TokenRequest, TokenResponse>(RefreshRoute, new());

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        renewed.UserId.Should().Be(session.UserId.ToString());
    }

    /// <summary>
    /// Verifies a renewal refused for any reason to do with the account ends the session it came from: its refresh
    /// token is spent, so the access token must not go on working by itself. A missing account is refused the
    /// same way, but deleting one deletes its refresh rows, so only a deletion in the middle of a renewal gets there.
    /// </summary>
    [Theory]
    [InlineData(Refusal.EmailNotVerified, HttpStatusCode.BadRequest, "emailNotVerified", "generalErrors")]
    [InlineData(Refusal.AccountInactive, HttpStatusCode.BadRequest, "userNotActive", "userId")]
    [InlineData(Refusal.StampChanged, HttpStatusCode.Unauthorized, null, "refreshToken")]
    public async Task A_Refused_Renewal_Ends_The_Session_It_Came_From(Refusal refusal, HttpStatusCode status, string? code, string field)
    {
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
        var session = await SessionForAsync(account.Username, tenant.Id);
        await ArrangeAsync(refusal, account.Id, tenant.Id);
        (await SessionStore.GetAsync(SessionIdOf(session), TestContext.Current.CancellationToken)).Should().NotBeNull("only the renewal ends it");

        var (response, problem) = await RefreshAsync(session);

        response.StatusCode.Should().Be(status);
        var error = problem.Errors.Should().ContainSingle().Subject;
        error.Name.Should().Be(field);
        if (code is not null)
        {
            error.Code.Should().Be(code);
        }

        await AssertEndedAsync(session);
    }

    /// <summary>
    /// Verifies a refused renewal whose session the store cannot delete answers 503, and that a stored job ends
    /// the session: its refresh token is spent, so no retry of the renewal would.
    /// </summary>
    [Fact]
    public async Task A_Refused_Renewal_The_Store_Fails_Is_Finished_By_A_Job()
    {
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
        var session = await SessionForAsync(account.Username, tenant.Id);
        var sessionId = SessionIdOf(session);
        await ArrangeAsync(Refusal.AccountInactive, account.Id, tenant.Id);
        Service<SessionStoreFaults>().MakeUndeletable(sessionId);

        var (response, problem) = await RefreshAsync(session);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        problem.Errors.Should().ContainSingle().Which.Code.Should().Be(ErrorCodes.SessionStoreUnavailable.Value);
        Service<SessionStoreFaults>().MakeReachable(sessionId);
        await AccountMailJobs.RunAsync(App.Services, StoredRevocationJobs(sessionId).Should().ContainSingle().Subject);
        await AssertEndedAsync(session);
    }

    /// <summary>
    /// Verifies a tenant dropped by a renewal comes back at a later one: the session belongs to the tenant all
    /// along, and only acts in none while its account may not act there. The membership and the tenant are changed
    /// with no endpoint involved, since an endpoint would end the session.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_Renewal_Returns_To_A_Tenant_An_Earlier_One_Dropped(bool suspended)
    {
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
        var session = await SessionForAsync(account.Username, tenant.Id);

        if (suspended)
        {
            await SetTenantStatusAsync(tenant.Id, TenantStatus.Suspended);
        }
        else
        {
            await MembershipService.RemoveAsync(tenant.Id, account.Id, TestContext.Current.CancellationToken);
        }

        (await SessionOfAsync(await session.RenewAsync()))!.TenantId.Should().BeNull("the account may not act in the tenant");
        (await SessionOfAsync(await session.RenewAsync()))!.TenantId.Should().BeNull("nothing has changed");

        if (suspended)
        {
            await SetTenantStatusAsync(tenant.Id, TenantStatus.Active);
        }
        else
        {
            await MembershipService.AddAsync(tenant.Id, account.Id, [], TestContext.Current.CancellationToken);
        }

        var returned = await SessionOfAsync(await session.RenewAsync());
        returned!.TenantId.Should().Be(tenant.Id, "the session still belongs to the tenant it was signed in to");
        returned.TenantIdentifier.Should().Be(tenant.Identifier);
    }

    /// <summary>
    /// Verifies a switch refused for an unverified email leaves the caller's session as it was: it works, and
    /// it renews.
    /// </summary>
    [Fact]
    public async Task A_Switch_Refused_For_An_Unverified_Email_Leaves_The_Session_Alone()
    {
        var current = await CreateTenantAsync();
        var strict = await CreateTenantAsync();
        var account = await CreateDualTenantMemberAsync(current.Id, strict.Id);
        var session = await SessionForAsync(account.Username, current.Id);
        RequireVerifiedEmail(strict.Id);

        var (response, problem) = await SwitchAsync<ProblemDetails>(session, strict.Id);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        problem.Errors.Should().ContainSingle().Which.Code.Should().Be(ErrorCodes.EmailNotVerified.Value);
        await AssertAliveAsync(session);
    }

    /// <summary>
    /// Verifies a switch whose session ends after the request was authenticated is refused before any session
    /// is stored: a revoked session cannot start a new one.
    /// </summary>
    [Fact]
    public async Task A_Switch_From_A_Session_Just_Ended_Issues_Nothing()
    {
        var first = await CreateTenantAsync();
        var second = await CreateTenantAsync();
        var account = await CreateDualTenantMemberAsync(first.Id, second.Id);
        var session = await SessionForAsync(account.Username, first.Id);
        var sessionId = SessionIdOf(session);
        var faults = Service<SessionStoreFaults>();
        // The first read authenticates the request; the session ends before the second.
        faults.BeforeNextGet(sessionId, _ =>
        {
            faults.BeforeNextGet(sessionId, _ => Service<ISessionRevocationService>().RevokeUserAsync(account.Id, TestContext.Current.CancellationToken));
            return Task.CompletedTask;
        });
        var issued = false;
        faults.AfterNextCreate(account.Id, _ =>
        {
            issued = true;
            return Task.CompletedTask;
        });

        var (response, problem) = await SwitchAsync<ProblemDetails>(session, second.Id);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        problem.Errors.Should().ContainSingle().Which.Code.Should().Be(ErrorCodes.SessionAccessChanged.Value);
        issued.Should().BeFalse("the refusal comes before anything is issued");
    }

    /// <summary>
    /// Verifies a store lost while the replaced session is being ended: the caller is answered 503, and the new
    /// session, which nobody was told of, is withdrawn rather than left behind.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_Issuance_That_Cannot_End_The_Replaced_Session_Leaves_No_New_One(bool renewal)
    {
        var first = await CreateTenantAsync();
        var second = await CreateTenantAsync();
        var account = await CreateDualTenantMemberAsync(first.Id, second.Id);
        var session = await SessionForAsync(account.Username, first.Id);
        var sessionId = SessionIdOf(session);
        string? issuedSessionId = null;
        var faults = Service<SessionStoreFaults>();
        faults.MakeUndeletable(sessionId);
        faults.AfterNextCreate(account.Id, issued =>
        {
            issuedSessionId = issued.SessionId;
            return Task.CompletedTask;
        });

        var (response, problem) = renewal
            ? await RefreshAsync(session)
            : await SwitchAsync<ProblemDetails>(session, second.Id);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        problem.Errors.Should().ContainSingle().Which.Code.Should().Be(ErrorCodes.SessionStoreUnavailable.Value);
        response.Headers.Contains("Set-Cookie").Should().BeFalse();
        issuedSessionId.Should().NotBeNull();
        (await SessionStore.GetAsync(issuedSessionId!, TestContext.Current.CancellationToken)).Should().BeNull("nobody holds it, so nothing would end it");
        (await DbContext.AuthTokens.AsNoTracking().AcrossAllTenants()
                .AnyAsync(row => row.UserId == account.Id, TestContext.Current.CancellationToken))
            .Should().BeFalse("neither session can be renewed");

        if (!renewal)
        {
            faults.MakeReachable(sessionId);
            (await SwitchAsync<TenantSwitchResponse>(session, second.Id)).Response.StatusCode
                .Should().Be(HttpStatusCode.OK, "the caller's session stands, so the switch can be made again");
        }
    }

    /// <summary>Makes the next renewal of an account acting in a tenant refused, without ending its sessions.</summary>
    private async Task ArrangeAsync(Refusal refusal, Guid userId, Guid tenantId)
    {
        var account = DbContext.Users.Where(user => user.Id == userId);
        var cancellationToken = TestContext.Current.CancellationToken;
        switch (refusal)
        {
            case Refusal.EmailNotVerified:
                RequireVerifiedEmail(tenantId);
                break;
            case Refusal.AccountInactive:
                await account.ExecuteUpdateAsync(set => set.SetProperty(user => user.IsActive, false), cancellationToken);
                break;
            case Refusal.StampChanged:
                await account.ExecuteUpdateAsync(set => set.SetProperty(user => user.SecurityStamp, Guid.NewGuid()), cancellationToken);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(refusal));
        }
    }

    /// <summary>Makes one tenant require a verified email, which no account the suite creates has.</summary>
    private void RequireVerifiedEmail(Guid tenantId)
        => Service<PlatformSettingOverlays>().Apply(tenantId, "General", new JsonObject { ["isEmailVerificationRequired"] = true });

    private Task SetTenantStatusAsync(Guid tenantId, TenantStatus status)
        => DbContext.Tenants.AcrossAllTenants()
            .Where(tenant => tenant.Id == tenantId)
            .ExecuteUpdateAsync(set => set.SetProperty(tenant => tenant.Status, status), TestContext.Current.CancellationToken);

    private static Task<TestResult<TResponse>> SwitchAsync<TResponse>(RenewableSession session, Guid tenantId)
        => session.Client.POSTAsync<TenantSwitchEndpoint, TenantSwitchRequest, TResponse>(new() { TenantId = tenantId });

    private Task<TestResult<TokenResponse>> RenewAsync(FastEndpoints.Security.TokenRequest request)
        => App.CreateClient(new ClientOptions { HandleCookies = false })
            .POSTAsync<FastEndpoints.Security.TokenRequest, TokenResponse>(RefreshRoute, request);

    /// <summary>The session a renewal answered, as a client presenting its tokens.</summary>
    private RenewableSession SessionOf(TokenResponse tokens)
    {
        var client = App.CreateClient(new ClientOptions { HandleCookies = false });
        TestsHelper.SetAuthToken(client, tokens.AccessToken);
        return new RenewableSession(App, client, Guid.Parse(tokens.UserId), tokens.RefreshToken);
    }
}
