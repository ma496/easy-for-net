using Backend.Features.Audit.Core;
using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Core.Sessions;
using Backend.Middleware;

namespace Backend.Features.Identity.Endpoints.Account;

/// <summary>
/// Anonymous POST endpoint that completes the password-reset flow by validating a
/// previously issued reset token and updating the user's password.
/// </summary>
/// <remarks>
/// Usable with no tenant established, because completing password recovery is one of the
/// account self-service flows that has to work with no tenant established: it acts on the account
/// the token names rather than on any tenant's data.
/// <para>
/// Every session of the account ends once the new password has committed: whoever held the old one is
/// locked out, and a reset that rolls back leaves the sessions working.
/// </para>
/// </remarks>
sealed class ResetPasswordEndpoint(ITokenService tokenService,
                                   IUserService userService,
                                   IPasswordHasher passwordHasher,
                                   ISessionRevocationService sessionRevocationService,
                                   IAccountLockoutService accountLockoutService,
                                   IAuditRecorder auditRecorder,
                                   AppDbContext dbContext)
    : Endpoint<ResetPasswordRequest>
{
    public override void Configure()
    {
        Post("reset-password");
        Group<AccountGroup>();
        Options(x => x.RequireRateLimiting(RateLimitPolicies.AuthStrict));
        AllowAnonymous();
    }

    public override async Task HandleAsync(ResetPasswordRequest request, CancellationToken cancellationToken)
    {
        var token = await tokenService.GetTokenAsync(request.Token, TokenPurpose.PasswordReset, cancellationToken);
        if (token == null)
        {
            this.ThrowError(ErrorCodes.InvalidToken);
        }
        if (!tokenService.ValidateToken(token))
        {
            this.ThrowError(ErrorCodes.TokenExpired);
        }
        var user = await userService.GetByIdAsync(token.UserId);
        if (user == null)
        {
            await Send.NotFoundAsync(cancellationToken);
            return;
        }
        user.PasswordHash = passwordHasher.HashPassword(request.Password);
        user.SecurityStamp = Guid.NewGuid();

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        using (auditRecorder.BeginEvent(user, AuditAction.PasswordReset))
        {
            await userService.UpdateAsync(user);
        }

        if (!await tokenService.UseTokenAsync(token, cancellationToken))
        {
            this.ThrowError(ErrorCodes.InvalidToken);
        }
        // Proving the mailbox ends a lockout and the run of failures before it, so a locked-out person can
        // get back in at once. Written in SQL inside the transaction: UpdateAsync never writes the lockout
        // columns, so a concurrent sign-in's count is not overwritten from the row loaded here.
        await accountLockoutService.ClearAsync(user.Id, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await sessionRevocationService.RevokeNowOrLaterAsync(service => service.RevokeUserAsync(user.Id, CancellationToken.None));

        await Send.OkAsync(cancellation: cancellationToken);
    }
}

/// <summary>
/// Request payload for resetting a password, supplying the reset token together with
/// the new password value.
/// </summary>
sealed class ResetPasswordRequest
{
    public string Token { get; set; } = null!;
    public string Password { get; set; } = null!;
}

/// <summary>
/// FluentValidation rules for <see cref="ResetPasswordRequest"/>, ensuring a valid, 
/// non-empty token and password.
/// </summary>
sealed class ResetPasswordRequestValidator : Validator<ResetPasswordRequest>
{
    public ResetPasswordRequestValidator()
    {
        RuleFor(x => x.Token)
            .NotEmpty();

        RuleFor(x => x.Password)
            .NotEmpty()
            .MinimumLength(8)
            .MaximumLength(50);
    }
}
