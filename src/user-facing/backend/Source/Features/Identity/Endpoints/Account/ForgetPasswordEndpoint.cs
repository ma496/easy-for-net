using Backend.External.Email;
using Backend.Features.Identity.Core;
using Backend.Settings;
using Backend.Middleware;

namespace Backend.Features.Identity.Endpoints.Account;

/// <summary>
/// Anonymous POST endpoint that initiates the password-reset flow by queuing a reset email to the
/// requesting user; the email job generates the reset token when it runs.
/// </summary>
/// <remarks>
/// The emailed link points at the site origin, <c>Web:DefaultDomain</c>.
/// <para>
/// Each request is counted against the address it names (<see cref="EmailAddressRateLimiter"/>) before
/// any account is looked up, and refused with 429 <c>tooManyRequests</c> past the address's allowance -
/// the same refusal whether or not an account holds the address.
/// </para>
/// </remarks>
sealed class ForgetPasswordEndpoint(IUserService userService,
                                    IEmailBackgroundJobs emailBackgroundJobs,
                                    IOptions<WebSetting> webSetting,
                                    EmailAddressRateLimiter emailAddressRateLimiter)
    : Endpoint<ForgetPasswordRequest, EmptyResponse>
{
    public override void Configure()
    {
        Post("forget-password");
        Group<AccountGroup>();
        Options(x => x.RequireRateLimiting(RateLimitPolicies.EmailSend));
        AllowAnonymous();
    }

    public override async Task HandleAsync(ForgetPasswordRequest request, CancellationToken cancellationToken)
    {
        // Counted before the address is looked up, so a refusal is the same for an address with an account
        // and one without: it reveals nothing.
        if (!await emailAddressRateLimiter.TryAcquireAsync(HttpContext, request.Email, cancellationToken))
        {
            return;
        }

        // Only the account's identifier is read; the job loads the address when it runs.
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var userId = await userService.Users()
            .AsNoTracking()
            .Where(u => u.EmailNormalized == normalizedEmail)
            .Select(u => (Guid?)u.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (userId is not { } id)
        {
            // Return success even if email doesn't exist to prevent email enumeration
            await Send.OkAsync(cancellationToken);
            return;
        }

        // Only the account, the kind and the origin travel as job arguments: the job generates the reset
        // token and builds the link when it runs, so the token is never stored with the job.
        emailBackgroundJobs.EnqueueAccountMail(id, AccountMailKind.PasswordReset, webSetting.Value.SiteOrigin());

        await Send.OkAsync(cancellationToken);
    }
}

/// <summary>
/// Request payload for initiating a password reset, containing the user's email address.
/// </summary>
sealed class ForgetPasswordRequest
{
    public string Email { get; set; } = null!;
}

/// <summary>
/// FluentValidation rules for <see cref="ForgetPasswordRequest"/>, ensuring a valid,
/// non-empty email address of reasonable length is supplied.
/// </summary>
sealed class ForgetPasswordValidator : Validator<ForgetPasswordRequest>
{
    public ForgetPasswordValidator()
    {
        RuleFor(x => x.Email)
            .NotEmpty()
            .EmailAddress()
            .MaximumLength(100);
    }
}
