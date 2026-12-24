using Backend.External.Email;
using Backend.Features.Audit.Core;
using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Tenancy.Core.Hosting;

namespace Backend.Features.Identity.Endpoints.Account;

/// <summary>
/// Authenticated POST endpoint that asks for the current user's email to be changed, after re-checking
/// their password. Nothing about the account's email changes here: the requested address is stored as the
/// pending email and becomes the account's email only once a link mailed to it is redeemed through
/// <see cref="ConfirmEmailChangeEndpoint"/>.
/// </summary>
/// <remarks>
/// Usable with no tenant established, because changing one's own email is account self-service: it acts
/// on the account rather than on any tenant's data.
/// <para>
/// Two mails are enqueued through <see cref="IEmailBackgroundJobs.EnqueueAccountMail"/> and sent with the
/// platform's settings: the confirmation link to the requested address and a notice, with no link, to the
/// current one. The job generates the token when it runs, so the token is never a job argument. A new
/// request replaces the pending address and invalidates every email-change token issued before it, so only
/// a link mailed for the latest request can confirm. The links point at the host the request came from
/// (<see cref="ITenantHostResolver.RequestOrigin"/>).
/// </para>
/// </remarks>
sealed class ChangeEmailEndpoint(AppDbContext dbContext,
                                 ICurrentUserService currentUserService,
                                 IUserService userService,
                                 ITokenService tokenService,
                                 IEmailBackgroundJobs emailBackgroundJobs,
                                 ITenantHostResolver tenantHostResolver,
                                 IAuditRecorder auditRecorder)
    : Endpoint<ChangeEmailRequest, EmptyResponse>
{
    public override void Configure()
    {
        Post("change-email");
        Group<AccountGroup>();
    }

    public override async Task HandleAsync(ChangeEmailRequest request, CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetCurrentUserId();
        var user = await dbContext.Users.FindAsync([userId], cancellationToken);
        if (user is null)
        {
            await Send.NotFoundAsync(cancellationToken);
            return;
        }

        if (!await userService.ValidatePasswordAsync(user, request.CurrentPassword))
        {
            this.ThrowError(x => x.CurrentPassword, ErrorCodes.InvalidCurrentPassword);
        }

        var newEmail = request.NewEmail.Trim();
        var newEmailNormalized = newEmail.ToLowerInvariant();
        if (newEmailNormalized == user.EmailNormalized)
        {
            this.ThrowError(x => x.NewEmail, ErrorCodes.NewEmailSameAsCurrent);
        }

        if (await dbContext.Users.AnyAsync(u => u.EmailNormalized == newEmailNormalized && u.Id != user.Id, cancellationToken))
        {
            this.ThrowError(x => x.NewEmail, ErrorCodes.EmailAlreadyExists);
        }

        // The pending address and the end of every earlier link stand or fall together: a request that
        // fails to save must not leave the previous request's link dead.
        await using (var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken))
        {
            user.PendingEmail = newEmail;
            using (auditRecorder.BeginEvent(user, AuditAction.EmailChangeRequested))
            {
                await dbContext.SaveChangesAsync(cancellationToken);
            }

            await tokenService.InvalidateTokensAsync(user.Id, TokenPurpose.EmailChange, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        var origin = tenantHostResolver.RequestOrigin(HttpContext);
        emailBackgroundJobs.EnqueueAccountMail(user.Id, AccountMailKind.EmailChangeConfirmation, origin);
        emailBackgroundJobs.EnqueueAccountMail(user.Id, AccountMailKind.EmailChangeNotice, origin);

        await Send.OkAsync(cancellationToken);
    }
}

/// <summary>
/// Request payload for asking to change the account's email: the requested address and the current
/// password, which re-authenticates the caller.
/// </summary>
sealed class ChangeEmailRequest
{
    public string NewEmail { get; set; } = null!;
    public string CurrentPassword { get; set; } = null!;
}

/// <summary>
/// FluentValidation rules for <see cref="ChangeEmailRequest"/>: a well-formed address of reasonable length
/// and a current password.
/// </summary>
sealed class ChangeEmailValidator : Validator<ChangeEmailRequest>
{
    public ChangeEmailValidator()
    {
        RuleFor(x => x.NewEmail).NotEmpty().EmailAddress().MaximumLength(100);
        RuleFor(x => x.CurrentPassword).NotEmpty();
    }
}
