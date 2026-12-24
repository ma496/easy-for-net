using System.Net.Http.Json;
using Backend.Features.Audit.Core;
using Backend.Features.Audit.Core.Entities;
using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Endpoints.Account;
using Backend.Tests.Fakes;
using static Backend.Tests.Features.Audit.AuditEntries;
using TokenRequest = Backend.Features.Identity.Endpoints.Account.TokenRequest;

namespace Backend.Tests.Features.Audit;

/// <summary>
/// Tests that each security event is recorded once, about the right account and for the right reason, and
/// that recording it never gets in the way of what it records. Lockouts are in <see cref="LockoutEventTests"/>.
/// </summary>
public class SecurityEventTests(App app) : AuditTestsBase(app)
{
    private const string WrongPassword = "Wrong#12345";
    private const string NewPassword = "Another#123";

    private AuditWriteFaults AuditWrites => Service<AuditWriteFaults>();

    [Fact]
    public async Task A_Session_Is_Recorded_When_It_Starts_And_Ends_And_Not_When_It_Is_Renewed()
    {
        var account = await CreateUserAsync();
        var session = await SessionForAsync(account.Username);
        var stored = await DbContext.AuthTokens.AsNoTracking()
            .Where(token => token.UserId == account.Id)
            .Select(token => new { token.AccessToken, token.RefreshToken })
            .SingleAsync(TestContext.Current.CancellationToken);
        var bearer = session.Client.DefaultRequestHeaders.Authorization!.Parameter!;
        await session.RenewAsync();
        await session.RenewAsync();
        (await session.Client.POSTAsync<SignoutEndpoint, EmptyResponse>()).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        var entries = await EntriesAsync<User>(account.Id);
        entries.Select(entry => entry.Action).Should().Equal(AuditAction.SignedIn, AuditAction.SignedOut);
        entries.Should().OnlyContain(entry => entry.ActorId == account.Id && entry.ActorName == account.Username
                                              && entry.EntityName == account.Username);
        await AssertNowhereInTheLogAsync(DbContext, bearer, stored.AccessToken, stored.RefreshToken);
    }

    [Fact]
    public async Task A_Wrong_Password_Is_Recorded_Without_An_Actor()
    {
        var account = await CreateUserAsync();

        await AssertRefusedAsync(Anonymous(), account.Username, WrongPassword, ErrorCodes.InvalidUsernamePassword);

        var entry = (await EntriesAsync<User>(account.Id)).Should().ContainSingle().Subject;
        entry.Action.Should().Be(AuditAction.SignInFailed);
        ReasonOf(entry).Should().Be("wrongPassword");
        entry.EntityName.Should().Be(account.Username);
        entry.ActorId.Should().BeNull("nobody has proven to be the account");
        entry.ActorName.Should().BeNull();
        entry.UserAgent.Should().Be(Browser);
    }

    [Fact]
    public async Task A_Refusal_After_The_Right_Password_Is_Recorded_With_Its_Code()
    {
        var account = await CreateUserAsync();
        await DbContext.Users.Where(user => user.Id == account.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.IsActive, false), TestContext.Current.CancellationToken);

        await AssertRefusedAsync(Anonymous(), account.Username, TestUsers.DefaultPassword, ErrorCodes.UserNotActive);

        var entry = (await EntriesAsync<User>(account.Id)).Should().ContainSingle().Subject;
        entry.Action.Should().Be(AuditAction.SignInFailed);
        ReasonOf(entry).Should().Be(ErrorCodes.UserNotActive.Value);
    }

    /// <summary>
    /// Verifies that what was typed for an account nobody has is stored nowhere, as people type passwords there.
    /// </summary>
    [Fact]
    public async Task An_Unknown_Name_Is_Recorded_Without_What_Was_Typed()
    {
        var typed = $"n{Guid.NewGuid():N}";
        var password = $"P{Guid.NewGuid():N}";
        var browser = $"Unknown/{Guid.NewGuid():N}";
        var client = Anonymous();
        client.DefaultRequestHeaders.UserAgent.Clear();
        client.DefaultRequestHeaders.UserAgent.ParseAdd(browser);

        await AssertRefusedAsync(client, typed, password, ErrorCodes.InvalidUsernamePassword);
        (await client.POSTAsync<TokenEndpoint, TokenRequest, ProblemDetails>(new() { IsEmail = true, Email = $"{typed}@example.com", Password = password }))
            .Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var entries = await DbContext.AuditLogs.AsNoTracking()
            .Where(entry => entry.UserAgent == browser)
            .ToListAsync(TestContext.Current.CancellationToken);
        entries.Should().HaveCount(2).And.OnlyContain(entry => entry.Action == AuditAction.SignInFailed
                                                               && entry.EntityType == null && entry.EntityId == null && entry.EntityName == null
                                                               && entry.ActorId == null && entry.ActorName == null);
        entries.Select(ReasonOf).Should().AllBe("unknownAccount");
        await AssertNowhereInTheLogAsync(DbContext, typed, password);
    }

    [Fact]
    public async Task A_Sign_In_Whose_Session_Is_Withdrawn_Is_A_Failed_One()
    {
        var account = await CreateUserAsync();
        Service<SessionStoreFaults>().AfterNextCreate(account.Id, _ => DbContext.Users.Where(user => user.Id == account.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.SecurityStamp, Guid.NewGuid()), TestContext.Current.CancellationToken));

        var (response, _) = await SignInAsync(Anonymous(), account.Username, TestUsers.DefaultPassword);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var entry = (await EntriesAsync<User>(account.Id)).Should().ContainSingle().Subject;
        entry.Action.Should().Be(AuditAction.SignInFailed);
        ReasonOf(entry).Should().Be(ErrorCodes.SessionAccessChanged.Value);
    }

    [Fact]
    public async Task Sessions_Start_And_End_While_The_Log_Cannot_Be_Written()
    {
        var account = await CreateUserAsync();
        AuditWrites.FailFor(account.Id);

        await AssertRefusedAsync(Anonymous(), account.Username, WrongPassword, ErrorCodes.InvalidUsernamePassword);
        var session = await SessionForAsync(account.Username);
        (await session.Client.GETAsync<GetInfoEndpoint, UserGetInfoResponse>()).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await session.Client.POSTAsync<SignoutEndpoint, EmptyResponse>()).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await session.Client.GETAsync<GetInfoEndpoint, ProblemDetails>()).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        AuditWrites.Recover(account.Id).Should().Be(3, "the failed sign-in, the sign-in and the sign-out each tried to write");
        (await EntriesAsync<User>(account.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_Client_That_Hangs_Up_Does_Not_Lose_The_Entry_Of_Its_Session()
    {
        var account = await CreateUserAsync();
        using var hangUp = new CancellationTokenSource();
        Service<SessionStoreFaults>().AfterNextCreate(account.Id, _ => hangUp.CancelAsync());

        await FluentActions.Awaiting(() => Anonymous().PostAsJsonAsync(
                "api/account/token", new { account.Username, Password = TestUsers.DefaultPassword }, hangUp.Token))
            .Should().ThrowAsync<OperationCanceledException>();

        (await EventuallyAsync(account.Id)).Action.Should().Be(AuditAction.SignedIn);
    }

    [Fact]
    public async Task Each_Change_Of_Password_Or_Email_Is_One_Entry_Holding_What_Changed()
    {
        var account = await CreateUserAsync();
        var newEmail = $"{Guid.NewGuid():N}@example.com";
        var tokens = Service<ITokenService>();

        var client = await ClientForAsync(account.Username);
        await RequestEmailChangeAsync(client, newEmail);
        await RequestEmailChangeAsync(client, newEmail);
        (await client.POSTAsync<ChangePasswordEndpoint, ChangePasswordRequest>(new() { CurrentPassword = TestUsers.DefaultPassword, NewPassword = NewPassword }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var emailToken = await tokens.GenerateTokenAsync(account.Id, TokenPurpose.EmailChange, newEmail);
        (await Anonymous().POSTAsync<ConfirmEmailChangeEndpoint, ConfirmEmailChangeRequest>(new() { Token = emailToken.Value }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var passwordToken = await tokens.GenerateTokenAsync(account.Id, TokenPurpose.PasswordReset);
        (await Anonymous().POSTAsync<ResetPasswordEndpoint, ResetPasswordRequest>(new() { Token = passwordToken.Value, Password = "Third#12345" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        await AssertNowhereInTheLogAsync(DbContext, emailToken.Value, passwordToken.Value);

        var entries = await ChangesOfAccountAsync(DbContext, account.Id);
        entries.Select(entry => entry.Action).Should().Equal(
            AuditAction.EmailChangeRequested, AuditAction.EmailChangeRequested, AuditAction.PasswordChanged,
            AuditAction.EmailChangeConfirmed, AuditAction.PasswordReset);
        entries.Should().OnlyContain(entry => entry.EntityName == account.Username);
        entries.Select(entry => entry.ActorId).Should().Equal(account.Id, account.Id, account.Id, null, null);

        FieldsOf(entries[0])["pendingEmail"].New!.GetValue<string>().Should().Be(newEmail);
        FieldsOf(entries[1]).Should().BeEmpty("the same address was asked for again");
        FieldsOf(entries[2]).Keys.Should().Equal("passwordHash");
        AssertWithheld(FieldsOf(entries[2])["passwordHash"]);
        var email = FieldsOf(entries[3])["email"];
        email.Old!.GetValue<string>().Should().Be(account.Email);
        email.New!.GetValue<string>().Should().Be(newEmail);
        FieldsOf(entries[4]).Keys.Should().Equal("passwordHash");
        AssertWithheld(FieldsOf(entries[4])["passwordHash"]);
    }

    [Fact]
    public async Task A_Reset_Whose_Entry_Cannot_Be_Written_Does_Not_Happen()
    {
        var account = await CreateUserAsync();
        var token = await Service<ITokenService>().GenerateTokenAsync(account.Id, TokenPurpose.PasswordReset);
        AuditWrites.FailFor(account.Id);
        (await Anonymous().POSTAsync<ResetPasswordEndpoint, ResetPasswordRequest>(new() { Token = token.Value, Password = NewPassword }))
            .IsSuccessStatusCode.Should().BeFalse("the change is saved with its entry or not at all");
        AuditWrites.Recover(account.Id).Should().Be(1);

        await SessionForAsync(account.Username);
        (await ChangesOfAccountAsync(DbContext, account.Id)).Should().BeEmpty();
    }

    /// <summary>
    /// Verifies that storing the same password under a stronger hash, which checking it may do, is not taken for
    /// a change of password.
    /// </summary>
    [Fact]
    public async Task Upgrading_A_Hash_Is_Not_Recorded()
    {
        var account = await CreateUserAsync();
        await StoreOutdatedHashAsync(account.Id);

        var client = await ClientForAsync(account.Username);

        (await StoredHashAsync(account.Id)).Should().StartWith("pbkdf2-sha256.1000.", "the sign-in upgraded it");
        (await EntriesAsync<User>(account.Id)).Select(entry => entry.Action).Should().Equal(AuditAction.SignedIn);

        await StoreOutdatedHashAsync(account.Id);
        await RequestEmailChangeAsync(client, $"{Guid.NewGuid():N}@example.com");

        (await StoredHashAsync(account.Id)).Should().StartWith("pbkdf2-sha256.1000.");
        var entry = (await ChangesOfAccountAsync(DbContext, account.Id)).Should().ContainSingle().Subject;
        entry.Action.Should().Be(AuditAction.EmailChangeRequested);
        FieldsOf(entry).Keys.Should().Equal("pendingEmail");
        await SessionForAsync(account.Username);
    }

    [Fact]
    public async Task Signing_Up_Is_The_Accounts_Creation()
    {
        var username = $"signup-{Guid.NewGuid():N}"[..30];
        var (response, _) = await SignupVisitorClient().POSTAsync<SignupEndpoint, SignupRequest, SignupResponse>(new()
        {
            Username = username,
            Email = $"{username}@example.com",
            Password = "Signup#123",
            ConfirmPassword = "Signup#123"
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var id = await DbContext.Users.Where(user => user.UsernameNormalized == username).Select(user => user.Id).SingleAsync(TestContext.Current.CancellationToken);
        var entries = await EntriesAsync<User>(id);
        entries.Should().NotContain(entry => entry.Action == AuditAction.Created);
        var entry = entries.Should().ContainSingle(entry => entry.Action == AuditAction.SignedUp).Subject;
        entry.EntityName.Should().Be(username);
        entry.ActorId.Should().BeNull();
        FieldsOf(entry)["email"].New!.GetValue<string>().Should().Be($"{username}@example.com");
        AssertWithheld(FieldsOf(entry)["passwordHash"]);
    }

    private HttpClient Anonymous()
    {
        var client = App.CreateClient(new ClientOptions { HandleCookies = false });
        client.DefaultRequestHeaders.UserAgent.ParseAdd(Browser);
        return client;
    }

    private static async Task<TestResult<ProblemDetails>> SignInAsync(HttpClient client, string username, string password)
        => await client.POSTAsync<TokenEndpoint, TokenRequest, ProblemDetails>(
            new() { Username = username, Password = password });

    private static async Task AssertRefusedAsync(HttpClient client, string username, string password, ErrorCode code)
    {
        var (response, problem) = await SignInAsync(client, username, password);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        problem.Errors.Should().ContainSingle().Which.Code.Should().Be(code.Value);
    }

    private static async Task RequestEmailChangeAsync(HttpClient client, string newEmail)
        => (await client.POSTAsync<ChangeEmailEndpoint, ChangeEmailRequest>(new() { NewEmail = newEmail, CurrentPassword = TestUsers.DefaultPassword }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

    private Task<int> StoreOutdatedHashAsync(Guid userId)
    {
        var hash = TestPasswordHasher.OutdatedHash(TestUsers.DefaultPassword);
        return DbContext.Users.Where(user => user.Id == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.PasswordHash, hash), TestContext.Current.CancellationToken);
    }

    private Task<string> StoredHashAsync(Guid userId)
        => DbContext.Users.Where(user => user.Id == userId).Select(user => user.PasswordHash).SingleAsync(TestContext.Current.CancellationToken);

    /// <summary>The one entry about an account, once a request nobody waits for has written it.</summary>
    private async Task<AuditLog> EventuallyAsync(Guid userId)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (await EntriesAsync<User>(userId) is [var entry])
            {
                return entry;
            }

            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        throw new TimeoutException("No entry was written.");
    }
}
