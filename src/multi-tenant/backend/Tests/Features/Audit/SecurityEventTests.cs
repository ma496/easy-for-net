using System.Net.Http.Json;
using Backend.Features.Audit.Core;
using Backend.Features.Audit.Core.Entities;
using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Endpoints.Account;
using Backend.Features.Tenancy.Core;
using Backend.Features.Tenancy.Core.Entities;
using Backend.Features.Tenancy.Endpoints.Tenants;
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
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
        var session = await SessionForAsync(account.Username);
        var stored = await DbContext.AuthTokens.AcrossAllTenants().AsNoTracking()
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
                                              && entry.EntityName == account.Username && entry.TenantId == tenant.Id);
        await AssertNowhereInTheLogAsync(DbContext, bearer, stored.AccessToken, stored.RefreshToken);
    }

    [Fact]
    public async Task A_Platform_Accounts_Session_In_A_Tenant_Is_In_The_Platforms_Log()
    {
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
        await MarkAsPlatformAccountAsync(account.Id);
        var client = await ClientForAsync(account.Username, tenant.Id);

        (await client.POSTAsync<SignoutEndpoint, EmptyResponse>()).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        var entries = await EntriesAsync<User>(account.Id);
        entries.Select(entry => entry.Action).Should().Equal(AuditAction.SignedIn, AuditAction.SignedOut);
        FieldsOf(entries[0])["tenant"].New!.GetValue<string>().Should().Be(tenant.IdentifierNormalized, "the session acted in the tenant");
        entries.Should().OnlyContain(entry => entry.TenantId == null && entry.ActorIsPlatform && entry.ActorId == account.Id);
    }

    [Fact]
    public async Task A_Wrong_Password_Is_Recorded_Without_An_Actor()
    {
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);

        await AssertRefusedAsync(Anonymous(), account.Username, WrongPassword, ErrorCodes.InvalidUsernamePassword);

        var entry = (await EntriesAsync<User>(account.Id)).Should().ContainSingle().Subject;
        entry.Action.Should().Be(AuditAction.SignInFailed);
        ReasonOf(entry).Should().Be("wrongPassword");
        entry.EntityName.Should().Be(account.Username);
        entry.ActorId.Should().BeNull("nobody has proven to be the account");
        entry.ActorName.Should().BeNull();
        entry.UserAgent.Should().Be(Browser);
        entry.TenantId.Should().BeNull("neither the address nor the request named a tenant");
    }

    [Fact]
    public async Task A_Refusal_After_The_Right_Password_Is_Recorded_With_Its_Code()
    {
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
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
        var client = HostClient(TenantHostingOverride.TenantHost((await CreateTenantAsync()).Identifier));
        client.DefaultRequestHeaders.UserAgent.Clear();
        client.DefaultRequestHeaders.UserAgent.ParseAdd(browser);

        await AssertRefusedAsync(client, typed, password, ErrorCodes.InvalidUsernamePassword);
        (await client.POSTAsync<TokenEndpoint, TokenRequest, ProblemDetails>(new() { IsEmail = true, Email = $"{typed}@example.com", Password = password }))
            .Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var entries = await DbContext.AuditLogs.AsNoTracking().AcrossAllTenants()
            .Where(entry => entry.UserAgent == browser)
            .ToListAsync(TestContext.Current.CancellationToken);
        entries.Should().HaveCount(2).And.OnlyContain(entry => entry.Action == AuditAction.SignInFailed
                                                               && entry.EntityType == null && entry.EntityId == null && entry.EntityName == null
                                                               && entry.ActorId == null && entry.ActorName == null && entry.TenantId == null);
        entries.Select(ReasonOf).Should().AllBe("unknownAccount");
        await AssertNowhereInTheLogAsync(DbContext, typed, password);
    }

    [Fact]
    public async Task A_Sign_In_Whose_Session_Is_Withdrawn_Is_A_Failed_One()
    {
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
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
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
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
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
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
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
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
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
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
        var tenant = await CreateTenantAsync();
        var account = await CreateTenantUserAsync(tenant.Id);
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
            ConfirmPassword = "Signup#123",
            TenantName = "Signed up",
            TenantIdentifier = NewTenantIdentifier()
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

    /// <summary>
    /// Verifies which log a refused sign-in is in: the one of the tenant the address or the request named, only
    /// for that tenant's own member, and the platform's otherwise.
    /// </summary>
    [Fact]
    public async Task A_Failed_Sign_In_Reaches_A_Tenant_Only_For_Its_Own_Member()
    {
        var tenant = await CreateTenantAsync();
        var member = await CreateTenantUserAsync(tenant.Id);
        var stranger = await CreateTenantUserAsync((await CreateTenantAsync()).Id);
        var platformMember = await CreateTenantUserAsync(tenant.Id);
        await MarkAsPlatformAccountAsync(platformMember.Id);

        foreach (var account in new[] { member, stranger, platformMember })
        {
            await AssertRefusedAsync(HostClient(TenantHostingOverride.TenantHost(tenant.Identifier)), account.Username, WrongPassword, ErrorCodes.InvalidUsernamePassword);
            await AssertRefusedAsync(Anonymous(), account.Username, WrongPassword, ErrorCodes.InvalidUsernamePassword, $" {tenant.Identifier.ToUpperInvariant()} ");
        }

        // The address decides over the request.
        await AssertRefusedAsync(HostClient(TenantHostingOverride.PlatformHost), member.Username, WrongPassword, ErrorCodes.InvalidUsernamePassword, tenant.Identifier);

        (await EntriesAsync<User>(member.Id)).Select(entry => entry.TenantId).Should().Equal(tenant.Id, tenant.Id, null);
        (await EntriesAsync<User>(stranger.Id)).Select(entry => entry.TenantId).Should().Equal([null, null]);
        (await EntriesAsync<User>(platformMember.Id)).Select(entry => entry.TenantId).Should().Equal([null, null]);
    }

    [Fact]
    public async Task A_Tenant_Name_No_Tenant_Can_Have_Does_Not_Keep_A_Failure_Out_Of_The_Log()
    {
        var account = await CreateTenantUserAsync((await CreateTenantAsync()).Id);

        await AssertRefusedAsync(Anonymous(), account.Username, WrongPassword, ErrorCodes.InvalidUsernamePassword, "a\0b");

        (await EntriesAsync<User>(account.Id)).Should().ContainSingle().Which.TenantId.Should().BeNull();
    }

    [Fact]
    public async Task A_Refusal_By_The_Tenant_Is_In_Its_Members_Tenants_Log()
    {
        var tenant = await CreateTenantAsync(TenantStatus.Suspended);
        var member = await CreateTenantUserAsync(tenant.Id);
        var stranger = await CreateAccountWithoutMembershipAsync();
        var host = HostClient(TenantHostingOverride.TenantHost(tenant.Identifier));

        await AssertRefusedAsync(host, member.Username, TestUsers.DefaultPassword, ErrorCodes.TenantSuspended);
        await AssertRefusedAsync(host, stranger.Username, TestUsers.DefaultPassword, ErrorCodes.NotTenantMember);

        var refused = (await EntriesAsync<User>(member.Id)).Should().ContainSingle().Subject;
        refused.TenantId.Should().Be(tenant.Id);
        ReasonOf(refused).Should().Be(ErrorCodes.TenantSuspended.Value);
        var unrelated = (await EntriesAsync<User>(stranger.Id)).Should().ContainSingle().Subject;
        unrelated.TenantId.Should().BeNull();
        ReasonOf(unrelated).Should().Be(ErrorCodes.NotTenantMember.Value);
    }

    [Fact]
    public async Task A_Reset_With_No_Session_Is_In_The_Log_Of_The_Tenant_The_Address_Names()
    {
        var tenant = await CreateTenantAsync();
        var member = await CreateTenantUserAsync(tenant.Id);
        var stranger = await CreateAccountWithoutMembershipAsync();
        var platformMember = await CreateTenantUserAsync(tenant.Id);
        await MarkAsPlatformAccountAsync(platformMember.Id);

        foreach (var (account, logTenantId) in new[] { (member, (Guid?)tenant.Id), (stranger, null), (platformMember, null) })
        {
            var token = await Service<ITokenService>().GenerateTokenAsync(account.Id, TokenPurpose.PasswordReset);
            (await HostClient(TenantHostingOverride.TenantHost(tenant.Identifier))
                    .POSTAsync<ResetPasswordEndpoint, ResetPasswordRequest>(new() { Token = token.Value, Password = NewPassword }))
                .StatusCode.Should().Be(HttpStatusCode.OK);

            var entry = (await EntriesAsync<User>(account.Id)).Should().ContainSingle().Subject;
            entry.Action.Should().Be(AuditAction.PasswordReset);
            entry.TenantId.Should().Be(logTenantId);
        }
    }

    /// <summary>
    /// Verifies that moving between tenants is recorded in the log of each, without telling either of the
    /// other, and a platform account's whole way only in the platform's log.
    /// </summary>
    [Fact]
    public async Task Entering_And_Leaving_A_Tenant_Is_Recorded()
    {
        var first = await CreateTenantAsync();
        var second = await CreateTenantAsync();
        var ordinary = await CreateDualTenantMemberAsync(first.Id, second.Id);
        var platform = await CreateDualTenantMemberAsync(first.Id, second.Id);
        await MarkAsPlatformAccountAsync(platform.Id);

        await SwitchAsync(await ClientForAsync(ordinary.Username, first.Id), second.Id);
        var client = await ClientForAsync(platform.Username);
        await SwitchAsync(client, first.Id);
        await SwitchAsync(client, second.Id);
        await ExitAsync(client);
        await ExitAsync(client);

        var moves = await EntriesAsync<User>(ordinary.Id);
        moves.Select(entry => (entry.Action, entry.TenantId)).Should().Equal(
            (AuditAction.SignedIn, first.Id), (AuditAction.TenantLeft, first.Id), (AuditAction.TenantEntered, second.Id));
        moves[1].Changes.Should().Contain(first.IdentifierNormalized)
            .And.NotContain(second.IdentifierNormalized, "a tenant is not told where the account went");
        moves[2].Changes.Should().Contain(second.IdentifierNormalized)
            .And.NotContain(first.IdentifierNormalized, "a tenant is not told where the account came from");
        var visit = await EntriesAsync<User>(platform.Id);
        visit.Select(entry => entry.Action).Should().Equal(
            [AuditAction.SignedIn, AuditAction.TenantEntered, AuditAction.TenantLeft, AuditAction.TenantEntered, AuditAction.TenantLeft],
            "the second exit left no tenant");
        visit.Should().OnlyContain(entry => entry.TenantId == null && entry.ActorIsPlatform && entry.ActorId == platform.Id);
        FieldsOf(visit[0]).Should().BeEmpty();
        FieldsOf(visit[1])["tenant"].New!.GetValue<string>().Should().Be(first.IdentifierNormalized);
        FieldsOf(visit[2])["tenant"].Old!.GetValue<string>().Should().Be(first.IdentifierNormalized);
        FieldsOf(visit[3])["tenant"].New!.GetValue<string>().Should().Be(second.IdentifierNormalized);
        FieldsOf(visit[4])["tenant"].Old!.GetValue<string>().Should().Be(second.IdentifierNormalized);
    }

    [Fact]
    public async Task A_Switch_Whose_Session_Is_Withdrawn_Is_Not_Recorded()
    {
        var first = await CreateTenantAsync();
        var second = await CreateTenantAsync();
        var account = await CreateDualTenantMemberAsync(first.Id, second.Id);
        var client = await ClientForAsync(account.Username, first.Id);
        Service<SessionStoreFaults>().AfterNextCreate(account.Id, _ => DbContext.Users.Where(user => user.Id == account.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.SecurityStamp, Guid.NewGuid()), TestContext.Current.CancellationToken));

        (await client.POSTAsync<TenantSwitchEndpoint, TenantSwitchRequest, ProblemDetails>(new() { TenantId = second.Id }))
            .Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        (await EntriesAsync<User>(account.Id)).Select(entry => entry.Action).Should().Equal(AuditAction.SignedIn);
    }

    [Fact]
    public async Task Redeeming_A_Ticket_Is_Recorded_Where_It_Leads()
    {
        var first = await CreateTenantAsync();
        var second = await CreateTenantAsync();
        var account = await CreateDualTenantMemberAsync(first.Id, second.Id);
        var signedIn = HostClient(TenantHostingOverride.TenantHost(first.Identifier));
        await TestsHelper.SetNewAuthTokenAsync(signedIn, account.Username, TestUsers.DefaultPassword);
        var secondHost = HostClient(TenantHostingOverride.TenantHost(second.Identifier));

        var ticket = await IssueTicketAsync(signedIn, second.Id);
        (await RedeemAsync(secondHost, ticket)).Should().Be(HttpStatusCode.OK);
        (await RedeemAsync(secondHost, ticket)).Should().Be(HttpStatusCode.BadRequest, "it is spent, and names nobody any more");
        var refused = await IssueTicketAsync(signedIn, second.Id);
        await DbContext.Tenants.Where(tenant => tenant.Id == second.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(tenant => tenant.Status, TenantStatus.Suspended), TestContext.Current.CancellationToken);
        (await RedeemAsync(secondHost, refused)).Should().Be(HttpStatusCode.BadRequest);

        var entries = await EntriesAsync<User>(account.Id);
        entries.Select(entry => (entry.Action, entry.TenantId)).Should().Equal(
            (AuditAction.SignedIn, first.Id), (AuditAction.SignInTicketRedeemed, second.Id), (AuditAction.SignInFailed, second.Id));
        entries[1].ActorId.Should().Be(account.Id);
        ReasonOf(entries[2]).Should().Be(ErrorCodes.TenantSuspended.Value);
        await AssertNowhereInTheLogAsync(DbContext, ticket, refused);
    }

    private static async Task SwitchAsync(HttpClient client, Guid tenantId)
    {
        var (response, switched) = await client.POSTAsync<TenantSwitchEndpoint, TenantSwitchRequest, TenantSwitchResponse>(new() { TenantId = tenantId });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        TestsHelper.SetAuthToken(client, switched.Session.AccessToken);
    }

    private static async Task ExitAsync(HttpClient client)
    {
        var (response, left) = await client.POSTAsync<TenantExitEndpoint, TenantExitResponse>();
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        TestsHelper.SetAuthToken(client, left.Session.AccessToken);
    }

    private static async Task<string> IssueTicketAsync(HttpClient client, Guid tenantId)
    {
        var (response, ticket) = await client.POSTAsync<SignInTicketEndpoint, SignInTicketRequest, SignInTicketResponse>(new() { TenantId = tenantId });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return ticket.Ticket;
    }

    private static async Task<HttpStatusCode> RedeemAsync(HttpClient client, string ticket)
        => (await client.POSTAsync<SignInTicketRedeemEndpoint, SignInTicketRedeemRequest, ProblemDetails>(new() { Ticket = ticket })).Response.StatusCode;

    /// <summary>A client whose every request is made to this host, with host resolution on.</summary>
    private HttpClient HostClient(string host)
    {
        var client = Anonymous();
        client.DefaultRequestHeaders.Host = host;
        client.DefaultRequestHeaders.Add(TenantHostingOverride.GateHeader, "on");
        return client;
    }

    private HttpClient Anonymous()
    {
        var client = App.CreateClient(new ClientOptions { HandleCookies = false });
        client.DefaultRequestHeaders.UserAgent.ParseAdd(Browser);
        return client;
    }

    private static async Task<TestResult<ProblemDetails>> SignInAsync(HttpClient client, string username, string password, string? tenantIdentifier = null)
        => await client.POSTAsync<TokenEndpoint, TokenRequest, ProblemDetails>(
            new() { Username = username, Password = password, TenantIdentifier = tenantIdentifier });

    private static async Task AssertRefusedAsync(HttpClient client, string username, string password, ErrorCode code, string? tenantIdentifier = null)
    {
        var (response, problem) = await SignInAsync(client, username, password, tenantIdentifier);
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
