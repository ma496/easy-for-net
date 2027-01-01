using System.Text.Json.Nodes;
using Backend.Features.Settings.Core;
using Backend.Tests.Fakes;

namespace Backend.Tests.Features.Identity.Sessions;

/// <summary>
/// Tests for what becomes of the session a renewal replaces: ended when the new one stands and when the renewal
/// is refused, and never joined by a second session when the store fails in between.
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
    /// Verifies a renewal finds its refresh token in the cookie alone, answers the pair sign-in does and sets
    /// each cookie once.
    /// </summary>
    [Fact]
    public async Task A_Renewal_Reads_The_Cookie_And_Sets_Each_Cookie_Once()
    {
        var session = await SessionForAsync((await CreateUserAsync()).Username);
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
        var session = await SessionForAsync((await CreateUserAsync()).Username);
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
        var account = await CreateUserAsync();
        var session = await SessionForAsync(account.Username);
        var client = await ArrangeAsync(refusal, account.Id);
        (await SessionStore.GetAsync(SessionIdOf(session), TestContext.Current.CancellationToken)).Should().NotBeNull("only the renewal ends it");

        var (response, problem) = await client.POSTAsync<FastEndpoints.Security.TokenRequest, ProblemDetails>(
            RefreshRoute, new() { UserId = session.UserId.ToString(), RefreshToken = session.RefreshToken });

        // The session first: that it ended is the point, and the field name is the smaller promise.
        await AssertEndedAsync(session);
        response.StatusCode.Should().Be(status);
        var error = problem.Errors.Should().ContainSingle().Subject;
        error.Name.Should().Be(field);
        if (code is not null)
        {
            error.Code.Should().Be(code);
        }
    }

    /// <summary>
    /// Verifies a refused renewal whose session the store cannot delete answers 503, and that a stored job ends
    /// the session: its refresh token is spent, so no retry of the renewal would.
    /// </summary>
    [Fact]
    public async Task A_Refused_Renewal_The_Store_Fails_Is_Finished_By_A_Job()
    {
        var account = await CreateUserAsync();
        var session = await SessionForAsync(account.Username);
        var sessionId = SessionIdOf(session);
        await ArrangeAsync(Refusal.AccountInactive, account.Id);
        Service<SessionStoreFaults>().MakeUndeletable(sessionId);

        var (response, problem) = await RefreshAsync(session);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        problem.Errors.Should().ContainSingle().Which.Code.Should().Be(ErrorCodes.SessionStoreUnavailable.Value);
        Service<SessionStoreFaults>().MakeReachable(sessionId);
        await AccountMailJobs.RunAsync(App.Services, StoredRevocationJobs(sessionId).Should().ContainSingle().Subject);
        await AssertEndedAsync(session);
    }

    /// <summary>
    /// Verifies a store lost while the replaced session is being ended: the caller is answered 503, and the new
    /// session, which nobody was told of, is withdrawn rather than left behind.
    /// </summary>
    [Fact]
    public async Task A_Renewal_That_Cannot_End_The_Replaced_Session_Leaves_No_New_One()
    {
        var account = await CreateUserAsync();
        var session = await SessionForAsync(account.Username);
        string? issuedSessionId = null;
        var faults = Service<SessionStoreFaults>();
        faults.MakeUndeletable(SessionIdOf(session));
        faults.AfterNextCreate(account.Id, issued =>
        {
            issuedSessionId = issued.SessionId;
            return Task.CompletedTask;
        });

        var (response, problem) = await RefreshAsync(session);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        problem.Errors.Should().ContainSingle().Which.Code.Should().Be(ErrorCodes.SessionStoreUnavailable.Value);
        response.Headers.Contains("Set-Cookie").Should().BeFalse();
        issuedSessionId.Should().NotBeNull();
        (await SessionStore.GetAsync(issuedSessionId!, TestContext.Current.CancellationToken)).Should().BeNull("nobody holds it, so nothing would end it");
        (await DbContext.AuthTokens.AsNoTracking()
                .AnyAsync(row => row.UserId == account.Id, TestContext.Current.CancellationToken))
            .Should().BeFalse("neither session can be renewed");
    }

    /// <summary>
    /// Makes the next renewal of an account refused, without ending its sessions.
    /// </summary>
    /// <returns>An anonymous client to renew on, the only one the email rule is turned on for.</returns>
    private async Task<HttpClient> ArrangeAsync(Refusal refusal, Guid userId)
    {
        var client = App.CreateClient(new ClientOptions { HandleCookies = false });
        var account = DbContext.Users.Where(user => user.Id == userId);
        var cancellationToken = TestContext.Current.CancellationToken;
        switch (refusal)
        {
            case Refusal.EmailNotVerified:
                OverlaySetting(client, GeneralSettingsProvider.GeneralSettingName, new JsonObject { ["isEmailVerificationRequired"] = true });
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

        return client;
    }
}
