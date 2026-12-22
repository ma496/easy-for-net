using Backend.External.Email;
using Backend.Features.Identity.Core;
using Backend.Features.Settings.Core;
using Backend.Features.Tenancy.Core.Hosting;
using Backend.Middleware;

namespace Backend.Features.Identity.Endpoints.Account;

/// <summary>
/// Anonymous POST endpoint that re-issues an email verification message to a user who
/// has not yet verified their email address.
/// </summary>
/// <remarks>
/// Usable with no tenant established, because re-issuing the verification email is one of
/// the account self-service flows that has to work with no tenant established: it acts on the
/// account's own email address, which an account created by self-service sign-up confirms before it
/// belongs to any tenant.
/// <para>
/// The emailed link points at the host the request came from - the tenant's origin on a tenant host, the
/// platform origin on the platform host, <c>Web:DefaultDomain</c> when the host names nothing - read from
/// the host alone, never from a signed-in caller's session (<see cref="ITenantHostResolver.RequestOrigin"/>).
/// </para>
/// <para>
/// While verification is required, each request is counted against the email address or username it
/// names (<see cref="EmailAddressRateLimiter"/>) before any account is looked up, and refused with 429
/// <c>tooManyRequests</c> past that identifier's allowance - the same refusal whether or not an account
/// holds it.
/// </para>
/// </remarks>
sealed class ResendVerifyEmailEndpoint(IUserService userService,
                               IEmailBackgroundJobs emailBackgroundJobs,
                               ITenantHostResolver tenantHostResolver,
                               ISettingProvider settingProvider,
                               EmailAddressRateLimiter emailAddressRateLimiter)
    : Endpoint<ResendVerifyEmailRequest, EmptyResponse>
{
    public override void Configure()
    {
        Post("resend-verify-email");
        Group<AccountGroup>();
        Options(x => x.RequireRateLimiting(RateLimitPolicies.EmailSend));
        AllowAnonymous();
    }

    public override async Task HandleAsync(ResendVerifyEmailRequest request, CancellationToken cancellationToken)
    {
        // The platform's value: the flow runs before, and independently of, any tenant.
        var generalSettings = await settingProvider.GetAsync<GeneralSettings>((Guid?)null, cancellationToken);
        if (!generalSettings.IsEmailVerificationRequired)
        {
            await Send.OkAsync(cancellationToken);
            return;
        }

        // Counted once a mail could be sent and before the account is looked up, so a refusal is the same
        // for an identifier with an account and one without: it reveals nothing.
        if (!await emailAddressRateLimiter.TryAcquireAsync(HttpContext, request.EmailOrUsername, cancellationToken))
        {
            return;
        }

        // Only what this flow reads: the account the mail is about and whether it is already verified; the
        // job loads the address when it runs.
        var emailOrUsername = request.EmailOrUsername.Trim().ToLowerInvariant();
        var user = await userService.Users()
            .AsNoTracking()
            .Where(u => u.EmailNormalized == emailOrUsername || u.UsernameNormalized == emailOrUsername)
            .Select(u => new { u.Id, u.IsEmailVerified })
            .FirstOrDefaultAsync(cancellationToken);
        if (user == null)
        {
            // For security reasons, don't reveal that the user doesn't exist
            await Send.OkAsync(cancellationToken);
            return;
        }

        if (user.IsEmailVerified)
        {
            await Send.OkAsync(cancellationToken);
            return;
        }

        // The job generates the verification token and builds the link when it runs, so the token is never
        // stored with the job.
        emailBackgroundJobs.EnqueueAccountMail(user.Id, AccountMailKind.EmailVerification, tenantHostResolver.RequestOrigin(HttpContext));

        await Send.OkAsync(cancellationToken);
    }
}

/// <summary>
/// Request payload for resending an email verification, accepting either the user's
/// email or username as a single identifier.
/// </summary>
sealed class ResendVerifyEmailRequest
{
    public string EmailOrUsername { get; set; } = null!;
}

/// <summary>
/// FluentValidation rules for <see cref="ResendVerifyEmailRequest"/>, requiring that
/// the email-or-username field is supplied.
/// </summary>
sealed class ResendVerifyEmailValidator : Validator<ResendVerifyEmailRequest>
{
    public ResendVerifyEmailValidator()
    {
        RuleFor(x => x.EmailOrUsername)
            .NotEmpty();
    }
}
