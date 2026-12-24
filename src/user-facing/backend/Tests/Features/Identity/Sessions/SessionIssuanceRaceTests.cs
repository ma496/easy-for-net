using Backend.Features.Identity.Endpoints.Account;
using Backend.Features.Identity.Endpoints.Users;
using Backend.Tests.Fakes;
using TokenRequest = Backend.Features.Identity.Endpoints.Account.TokenRequest;

namespace Backend.Tests.Features.Identity.Sessions;

/// <summary>
/// Tests that an account deleted in the middle of a sign-in or a renewal is left with no session, although the
/// deletion ended its sessions before the new one had a refresh-token row to find it by.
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
        var account = await CreateUserAsync();
        var admin = await ClientForAsync((await CreateUserAsync(await CreateRoleAsync(Allow.User_Delete))).Username);
        var existing = await SessionForAsync(account.Username);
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
                new() { Username = account.Username, Password = TestUsers.DefaultPassword })).Response.StatusCode;
        }

        ((int)status).Should().BeGreaterThanOrEqualTo(400);
        issuedSessionId.Should().NotBeNull();
        (await SessionStore.GetAsync(issuedSessionId!, TestContext.Current.CancellationToken)).Should().BeNull("nothing else would end it");
    }
}
