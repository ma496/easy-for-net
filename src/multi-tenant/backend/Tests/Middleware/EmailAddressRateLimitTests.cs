using System.Text.Json.Nodes;
using Backend.Features.Identity.Endpoints.Account;
using Backend.Middleware;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting.Internal;

namespace Backend.Tests.Middleware;

/// <summary>
/// Tests the per-email-address half of <c>email-send</c> (<see cref="EmailAddressRateLimiter"/>) on the
/// low-limit host: the endpoints that mail an address the caller names answer 429 <c>tooManyRequests</c>
/// once that address has been asked for its allowance, whether or not an account holds it.
/// </summary>
/// <remarks>
/// Every request here is sent from an address of its own (an anonymous client naming none gets a new one
/// for each request), so the per-IP <c>email-send</c> policy and the global limit never count twice in one
/// bucket: whatever refuses is the per-email-address count.
/// </remarks>
public class EmailAddressRateLimitTests(RateLimitedApp app) : RateLimitedAppTestsBase(app)
{
    /// <summary>
    /// Verifies that forget-password is refused past the address's allowance for an address an account
    /// holds and for one nobody holds, with the same answer - so the refusal reveals nothing - and that
    /// the address is counted as the app normalizes it, whatever its case or surrounding spaces.
    /// </summary>
    [Fact]
    public async Task Forget_Password_Is_Refused_Past_The_Address_Limit_For_Known_And_Unknown_Alike()
    {
        var user = await CreateTenantUserAsync(TestTenants.BootstrapTenantId);
        var unknown = UnknownEmail();

        var (knownRefused, knownProblem) = await ExhaustForgetPasswordAsync(user.Email);
        var (unknownRefused, unknownProblem) = await ExhaustForgetPasswordAsync(unknown);

        AssertTooManyRequests(knownRefused, knownProblem);
        AssertTooManyRequests(unknownRefused, unknownProblem);
        knownProblem.Should().BeEquivalentTo(unknownProblem, options => options.Excluding(problem => problem.TraceId),
            "an address with an account and one without are refused alike");
    }

    /// <summary>
    /// Verifies that an address's spent allowance is its own: another address is still accepted.
    /// </summary>
    [Fact]
    public async Task Another_Address_Is_Still_Accepted()
    {
        var (refused, problem) = await ExhaustForgetPasswordAsync(UnknownEmail());
        AssertTooManyRequests(refused, problem);

        var (accepted, _) = await VisitorClient()
            .POSTAsync<ForgetPasswordEndpoint, ForgetPasswordRequest, EmptyResponse>(new() { Email = UnknownEmail() });

        accepted.StatusCode.Should().Be(HttpStatusCode.OK, "another address has an allowance of its own");
    }

    /// <summary>
    /// Verifies that a sign-up is counted against the new account's address before it is looked up: the
    /// first creates the account, the next is refused as taken, and the one past the allowance is refused
    /// with 429 rather than told the address is taken.
    /// </summary>
    [Fact]
    public async Task Signup_Is_Refused_Past_The_Address_Limit()
    {
        var email = UnknownEmail();

        var (created, _) = await SignupVisitorClient().POSTAsync<SignupEndpoint, SignupRequest, SignupResponse>(SignupFor(email));
        created.StatusCode.Should().Be(HttpStatusCode.OK, "the first sign-up is within the address's allowance");

        for (var i = 1; i < RateLimitedApp.EmailSendAddressPermitLimit; i++)
        {
            var (taken, _) = await SignupVisitorClient().POSTAsync<SignupEndpoint, SignupRequest, ProblemDetails>(SignupFor(email));
            taken.StatusCode.Should().Be(HttpStatusCode.BadRequest, "sign-up {0} is within the allowance, and the address is taken", i + 1);
        }

        var (refused, problem) = await SignupVisitorClient().POSTAsync<SignupEndpoint, SignupRequest, ProblemDetails>(SignupFor(email));

        AssertTooManyRequests(refused, problem);
    }

    /// <summary>
    /// Verifies that a sign-up refused because its username is taken spends none of the address's
    /// allowance: that refusal does not depend on the address and mails nothing, so after as many such
    /// attempts as the allowance holds, a sign-up for the same address still goes through.
    /// </summary>
    [Fact]
    public async Task Signup_With_A_Taken_Username_Spends_No_Permit()
    {
        var existing = await CreateTenantUserAsync(TestTenants.BootstrapTenantId);
        var email = UnknownEmail();

        for (var i = 0; i < RateLimitedApp.EmailSendAddressPermitLimit; i++)
        {
            var (taken, problem) = await SignupVisitorClient().POSTAsync<SignupEndpoint, SignupRequest, ProblemDetails>(
                SignupFor(email, existing.Username));
            taken.StatusCode.Should().Be(HttpStatusCode.BadRequest, "attempt {0} names a taken username", i + 1);
            problem.Errors.Should().ContainSingle(error => error.Code == ErrorCodes.UsernameAlreadyExists.Value);
        }

        var (created, _) = await SignupVisitorClient().POSTAsync<SignupEndpoint, SignupRequest, SignupResponse>(SignupFor(email));

        created.StatusCode.Should().Be(HttpStatusCode.OK, "the address's allowance is untouched by the taken-username attempts");
    }

    /// <summary>
    /// Verifies that resending the verification email, while verification is required, is counted against
    /// the identifier it names, whether or not an account holds it.
    /// </summary>
    [Fact]
    public async Task Resend_Verify_Email_Is_Refused_Past_The_Address_Limit()
    {
        var email = UnknownEmail();
        var verificationRequired = new JsonObject { ["isEmailVerificationRequired"] = true };

        for (var i = 0; i < RateLimitedApp.EmailSendAddressPermitLimit; i++)
        {
            var (answered, _) = await AllowSignup(VisitorClient(), verificationRequired)
                .POSTAsync<ResendVerifyEmailEndpoint, ResendVerifyEmailRequest, EmptyResponse>(new() { EmailOrUsername = email });
            answered.StatusCode.Should().Be(HttpStatusCode.OK, "request {0} is within the address's allowance", i + 1);
        }

        var (refused, problem) = await AllowSignup(VisitorClient(), verificationRequired)
            .POSTAsync<ResendVerifyEmailEndpoint, ResendVerifyEmailRequest, ProblemDetails>(new() { EmailOrUsername = email });

        AssertTooManyRequests(refused, problem);
    }

    /// <summary>
    /// Verifies that a per-address figure of zero or less is refused when the limiter is registered, so a
    /// misconfigured deployment fails to start rather than refusing or allowing every email.
    /// </summary>
    [Theory]
    [InlineData("AddressPermitLimit", "0")]
    [InlineData("AddressWindowMinutes", "-1")]
    public void A_Non_Positive_Address_Figure_Is_Refused_On_Start(string key, string value)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [$"RateLimit:EmailSend:{key}"] = value })
            .Build();

        var register = () => new ServiceCollection().AddAppRateLimiter(configuration, new HostingEnvironment { EnvironmentName = "Production" });

        register.Should().Throw<InvalidOperationException>().WithMessage($"RateLimit:EmailSend:{key} must be greater than zero.");
    }

    /// <summary>
    /// Asks forget-password for <paramref name="email"/> up to the address's allowance - each from a new
    /// client address, varying the case and spaces - and returns the answer to the request past it.
    /// </summary>
    private async Task<(HttpResponseMessage Response, ProblemDetails Problem)> ExhaustForgetPasswordAsync(string email)
    {
        for (var i = 0; i < RateLimitedApp.EmailSendAddressPermitLimit; i++)
        {
            var spelling = i % 2 == 0 ? email : $"  {email.ToUpperInvariant()} ";
            var (answered, _) = await VisitorClient()
                .POSTAsync<ForgetPasswordEndpoint, ForgetPasswordRequest, EmptyResponse>(new() { Email = spelling });
            answered.StatusCode.Should().Be(HttpStatusCode.OK, "request {0} is within the address's allowance", i + 1);
        }

        var (refused, problem) = await VisitorClient()
            .POSTAsync<ForgetPasswordEndpoint, ForgetPasswordRequest, ProblemDetails>(new() { Email = email });
        return (refused, problem);
    }

    /// <summary>An anonymous client naming no address, so each of its requests comes from a new one.</summary>
    private HttpClient VisitorClient() => App.CreateClient(new ClientOptions { HandleCookies = false });

    private static string UnknownEmail() => $"nobody-{Guid.NewGuid():N}@example.com";

    private static SignupRequest SignupFor(string email, string? username = null)
        => new()
        {
            Username = username ?? $"signup-{Guid.NewGuid():N}",
            Email = email,
            Password = "Signup#123",
            ConfirmPassword = "Signup#123",
            TenantName = $"Tenant {Guid.NewGuid():N}",
            TenantIdentifier = NewTenantIdentifier()
        };

    private static void AssertTooManyRequests(HttpResponseMessage response, ProblemDetails problem)
    {
        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        problem.Errors.Should().ContainSingle();
        problem.Errors.Single().Code.Should().Be(ErrorCodes.TooManyRequests.Value);
        response.Headers.TryGetValues("Retry-After", out var values).Should().BeTrue("the limiter knows when a permit frees up");
        int.TryParse(values!.Single(), out var seconds).Should().BeTrue();
        seconds.Should().BeInRange(1, RateLimitedApp.WindowMinutes * 60);
    }
}
