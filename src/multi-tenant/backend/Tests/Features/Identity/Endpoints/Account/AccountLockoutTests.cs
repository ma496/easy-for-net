using Backend.Features.Identity.Core;
using Microsoft.Extensions.Options;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Endpoints.Account;
using Backend.Tests.Features.Tenancy;
using TokenRequest = Backend.Features.Identity.Endpoints.Account.TokenRequest;

namespace Backend.Tests.Features.Identity.Endpoints.Account;

/// <summary>
/// Tests the account lockout on <see cref="TokenEndpoint"/>: the threshold's wrong passwords lock the
/// account for a back-off that doubles with each lockout in a row, a locked account is refused with 429
/// <c>accountLockedOut</c> and <c>Retry-After</c> before its password is checked, and a successful sign-in,
/// a password reset and a confirmed email change each clear it.
/// </summary>
/// <remarks>
/// Every test locks an account it made itself, never a seeded one other classes sign in with. A lockout
/// is ended by moving <c>LockoutEnd</c> into the past, never by waiting. They run on
/// <see cref="RateLimitedApp"/>, which turns the lockout on (the main host leaves it at the Testing default
/// of no lockout, since the suite signs its seeded accounts in concurrently) and whose collection runs
/// alone, so a burst a test sends is the only one its account sees. Every request is anonymous and names
/// no client address, so each comes from a new one and the per-address <c>auth-strict</c> limit never
/// refuses it.
/// </remarks>
public class AccountLockoutTests(RateLimitedApp app) : RateLimitedAppTestsBase(app)
{
    private const string WrongPassword = "Wrong#12345";

    /// <summary>The lockout figures the host runs with (<see cref="RateLimitedApp"/> sets them).</summary>
    private LockoutSetting Lockout => Service<IOptions<AuthSetting>>().Value.Lockout;

    private int Threshold => Lockout.Threshold;

    /// <summary>The <c>Retry-After</c> range a lockout of <paramref name="minutes"/> is refused with, read moments after it began.</summary>
    private static (int Low, int High) AboutMinutes(double minutes) => ((int)(minutes * 60) - 10, (int)(minutes * 60));

    [Fact]
    public async Task Threshold_Wrong_Passwords_Lock_Out_Even_The_Right_Password()
    {
        var account = await CreateLockableAccountAsync();

        for (var attempt = 0; attempt < Threshold; attempt++)
        {
            (await RefusalCodeAsync(account.Username, WrongPassword)).Should().Be((HttpStatusCode.BadRequest, ErrorCodes.InvalidUsernamePassword.Value),
                "every wrong password up to the threshold is refused as a wrong password");
        }

        var (response, problem) = await SignInAsync<ProblemDetails>(account.Username, TestUsers.DefaultPassword);

        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        problem.Errors.Should().ContainSingle().Which.Code.Should().Be(ErrorCodes.AccountLockedOut.Value);
        var (low, high) = AboutMinutes(Lockout.FirstBackoffMinutes);
        RetryAfterSeconds(response).Should().BeInRange(low, high, "the first lockout lasts the first back-off");
    }

    [Fact]
    public async Task Signs_In_Again_Once_The_Lockout_Has_Passed()
    {
        var account = await CreateLockableAccountAsync();
        await LockOutAsync(account.Username);

        await MoveLockoutIntoThePastAsync(account.Id);

        (await SignInAsync<TokenResponse>(account.Username, TestUsers.DefaultPassword)).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await LockoutStateAsync(account.Id)).Should().Be((0, null, 0), "a successful sign-in clears the count, the lockout and the lockouts in a row");
    }

    [Fact]
    public async Task The_Second_Lockout_Lasts_Twice_As_Long()
    {
        var account = await CreateLockableAccountAsync();

        var first = await LockOutAsync(account.Username);
        await MoveLockoutIntoThePastAsync(account.Id);
        var second = await LockOutAsync(account.Username);

        var (firstLow, firstHigh) = AboutMinutes(Lockout.BackoffFor(0).TotalMinutes);
        var (secondLow, secondHigh) = AboutMinutes(Lockout.BackoffFor(1).TotalMinutes);
        Lockout.BackoffFor(1).Should().Be(Lockout.BackoffFor(0) * 2, "the host's figures leave room to double once");
        first.Should().BeInRange(firstLow, firstHigh);
        second.Should().BeInRange(secondLow, secondHigh, "a lockout in a row doubles the one before");
    }

    [Fact]
    public async Task A_Successful_Sign_In_Clears_The_Count()
    {
        var account = await CreateLockableAccountAsync();

        await WrongPasswordsAsync(account.Username, Threshold - 1);
        (await SignInAsync<TokenResponse>(account.Username, TestUsers.DefaultPassword)).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        await WrongPasswordsAsync(account.Username, Threshold - 1);

        (await SignInAsync<TokenResponse>(account.Username, TestUsers.DefaultPassword)).Response.StatusCode.Should().Be(HttpStatusCode.OK,
            "the failures before the successful sign-in no longer count");
    }

    [Fact]
    public async Task A_Password_Reset_Clears_The_Lockout()
    {
        var account = await CreateLockableAccountAsync();
        await LockOutAsync(account.Username);
        var token = await Service<ITokenService>().GenerateTokenAsync(account.Id, TokenPurpose.PasswordReset);
        const string newPassword = "Reset#12345";

        (await Client.POSTAsync<ResetPasswordEndpoint, ResetPasswordRequest>(new() { Token = token.Value, Password = newPassword }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await LockoutStateAsync(account.Id)).Should().Be((0, null, 0));
        (await SignInAsync<TokenResponse>(account.Username, newPassword)).Response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_Confirmed_Email_Change_Clears_The_Lockout()
    {
        var account = await CreateLockableAccountAsync();
        await LockOutAsync(account.Username);
        var newEmail = $"lockout-{Guid.NewGuid():N}@example.com";
        var stored = await DbContext.Users.SingleAsync(user => user.Id == account.Id, TestContext.Current.CancellationToken);
        stored.PendingEmail = newEmail;
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        var token = await Service<ITokenService>().GenerateTokenAsync(account.Id, TokenPurpose.EmailChange, newEmail.ToLowerInvariant());

        (await Client.POSTAsync<ConfirmEmailChangeEndpoint, ConfirmEmailChangeRequest>(new() { Token = token.Value }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await LockoutStateAsync(account.Id)).Should().Be((0, null, 0));
        (await SignInAsync<TokenResponse>(account.Username, TestUsers.DefaultPassword)).Response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_Unknown_Account_Answers_As_A_Wrong_Password_Does()
    {
        var account = await CreateLockableAccountAsync();

        var wrongUsername = await RefusalCodeAsync(account.Username, WrongPassword);
        var unknownUsername = await RefusalCodeAsync($"nobody{Guid.NewGuid():N}"[..30], WrongPassword);
        var wrongEmail = await RefusalCodeByEmailAsync(account.Email, WrongPassword);
        var unknownEmail = await RefusalCodeByEmailAsync($"nobody-{Guid.NewGuid():N}@example.com", WrongPassword);

        unknownUsername.Should().Be(wrongUsername).And.Be((HttpStatusCode.BadRequest, ErrorCodes.InvalidUsernamePassword.Value));
        unknownEmail.Should().Be(wrongEmail).And.Be((HttpStatusCode.BadRequest, ErrorCodes.InvalidEmailPassword.Value));
    }

    [Fact]
    public async Task Concurrent_Wrong_Passwords_Are_All_Counted()
    {
        var account = await CreateLockableAccountAsync();

        var refusals = await Task.WhenAll(Enumerable.Range(0, Threshold)
            .Select(_ => RefusalCodeAsync(account.Username, WrongPassword)));

        refusals.Should().AllBeEquivalentTo((HttpStatusCode.BadRequest, ErrorCodes.InvalidUsernamePassword.Value));
        (await RefusalCodeAsync(account.Username, TestUsers.DefaultPassword))
            .Should().Be((HttpStatusCode.TooManyRequests, ErrorCodes.AccountLockedOut.Value), "each of the concurrent failures counted");
        (await LockoutStateAsync(account.Id)).ConsecutiveLockouts.Should().Be(1, "the threshold was reached once, so the lockout applied once");
    }

    [Fact]
    public async Task A_Burst_Past_The_Threshold_Verifies_No_More_Than_The_Threshold()
    {
        var account = await CreateLockableAccountAsync();

        var answers = await Task.WhenAll(Enumerable.Range(0, Threshold * 3)
            .Select(_ => RefusalCodeAsync(account.Username, WrongPassword)));

        answers.Count(answer => answer == (HttpStatusCode.BadRequest, ErrorCodes.InvalidUsernamePassword.Value))
            .Should().Be(Threshold, "an attempt is counted before its password is verified, and one past the threshold is never verified");
        answers.Count(answer => answer == (HttpStatusCode.TooManyRequests, ErrorCodes.AccountLockedOut.Value))
            .Should().Be(Threshold * 2);
        var state = await LockoutStateAsync(account.Id);
        state.ConsecutiveLockouts.Should().Be(1, "the burst locked the account once, not once per threshold's worth of attempts");
        state.LockoutEnd.Should().NotBeNull();
        state.AccessFailedCount.Should().Be(0, "attempts refused unverified are not carried into the next window");
    }

    [Fact]
    public async Task Updating_A_Stale_Account_Leaves_Its_Lockout_Alone()
    {
        var account = await CreateLockableAccountAsync();
        var stale = await DbContext.Users.SingleAsync(user => user.Id == account.Id, TestContext.Current.CancellationToken);
        await LockOutAsync(account.Username);
        var locked = await LockoutStateAsync(account.Id);

        stale.FirstName = "Renamed";
        stale.AccessFailedCount = 2;
        stale.LockoutEnd = null;
        stale.ConsecutiveLockouts = 7;
        await UserService.UpdateAsync(stale);

        (await LockoutStateAsync(account.Id)).Should().Be(locked, "an account update never writes the lockout columns, whatever the loaded row holds");
    }

    [Fact]
    public async Task A_Platform_Account_Is_Locked_Out_Too()
    {
        var account = await CreateAccountWithoutMembershipAsync();
        await MarkAsPlatformAccountAsync(account.Id);

        await LockOutAsync(account.Username);

        (await RefusalCodeAsync(account.Username, TestUsers.DefaultPassword))
            .Should().Be((HttpStatusCode.TooManyRequests, ErrorCodes.AccountLockedOut.Value));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(3, 8)]
    [InlineData(4, 15)]
    [InlineData(40, 15)]
    public void The_Back_Off_Doubles_Up_To_Its_Cap(int previousLockouts, int minutes)
    {
        new LockoutSetting().BackoffFor(previousLockouts).Should().Be(TimeSpan.FromMinutes(minutes));
    }

    /// <summary>An ordinary account with one membership, so the right password signs it in with no tenant named.</summary>
    private async Task<User> CreateLockableAccountAsync()
    {
        var tenant = await CreateTenantAsync();
        return await CreateTenantUserAsync(tenant.Id);
    }

    /// <summary>Gives the threshold's wrong passwords, then returns the <c>Retry-After</c> the right one is refused with.</summary>
    private async Task<int> LockOutAsync(string username)
    {
        await WrongPasswordsAsync(username, Threshold);

        var (response, _) = await SignInAsync<ProblemDetails>(username, TestUsers.DefaultPassword);
        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        return RetryAfterSeconds(response);
    }

    private async Task WrongPasswordsAsync(string username, int count)
    {
        for (var attempt = 0; attempt < count; attempt++)
        {
            (await RefusalCodeAsync(username, WrongPassword)).Should().Be((HttpStatusCode.BadRequest, ErrorCodes.InvalidUsernamePassword.Value));
        }
    }

    private async Task MoveLockoutIntoThePastAsync(Guid userId)
        => await DbContext.Users
            .Where(user => user.Id == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.LockoutEnd, DateTime.UtcNow.AddSeconds(-1)), TestContext.Current.CancellationToken);

    private async Task<(int AccessFailedCount, DateTime? LockoutEnd, int ConsecutiveLockouts)> LockoutStateAsync(Guid userId)
    {
        var state = await DbContext.Users
            .AsNoTracking()
            .Where(user => user.Id == userId)
            .Select(user => new { user.AccessFailedCount, user.LockoutEnd, user.ConsecutiveLockouts })
            .SingleAsync(TestContext.Current.CancellationToken);
        return (state.AccessFailedCount, state.LockoutEnd, state.ConsecutiveLockouts);
    }

    private async Task<TestResult<TResponse>> SignInAsync<TResponse>(string username, string password)
        => await Client.POSTAsync<TokenEndpoint, TokenRequest, TResponse>(new() { Username = username, Password = password });

    private async Task<(HttpStatusCode Status, string? Code)> RefusalCodeAsync(string username, string password)
    {
        var (response, problem) = await SignInAsync<ProblemDetails>(username, password);
        return (response.StatusCode, problem?.Errors.SingleOrDefault()?.Code);
    }

    private async Task<(HttpStatusCode Status, string? Code)> RefusalCodeByEmailAsync(string email, string password)
    {
        var (response, problem) = await Client.POSTAsync<TokenEndpoint, TokenRequest, ProblemDetails>(
            new() { IsEmail = true, Email = email, Password = password });
        return (response.StatusCode, problem?.Errors.SingleOrDefault()?.Code);
    }

    private static int RetryAfterSeconds(HttpResponseMessage response)
    {
        var delta = response.Headers.RetryAfter?.Delta;
        delta.Should().NotBeNull("a lockout refusal says how long to wait, in seconds");
        return (int)delta.GetValueOrDefault().TotalSeconds;
    }
}
