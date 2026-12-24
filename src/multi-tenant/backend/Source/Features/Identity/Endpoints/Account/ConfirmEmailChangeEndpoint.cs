using Backend.Features.Audit.Core;
using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Core.Sessions;
using Npgsql;
using Backend.Middleware;

namespace Backend.Features.Identity.Endpoints.Account;

/// <summary>
/// Anonymous POST endpoint that completes an email change: it redeems the token mailed to the requested
/// address and makes that address the account's email.
/// </summary>
/// <remarks>
/// Usable with no tenant established, because confirming an email change is one of the account
/// self-service flows that has to work with no tenant established: it acts on the account the token names
/// and on nothing that belongs to a tenant, whatever tenant a signed-in caller of it acts in.
/// <para>
/// The pending address becomes the account's email, verified, the pending address is cleared, the token is
/// consumed and the account's security stamp rotates - all in one transaction. The token must have been
/// issued for the address now pending (<see cref="Token.Target"/>); one mailed to an address a newer
/// request replaced is refused with <c>invalidToken</c>. Once that has committed,
/// every session of the account ends, so whoever was signed in signs in again with the new address.
/// </para>
/// <para>
/// When another account has taken the address since the change was asked for, the answer is
/// <c>emailAlreadyExists</c> and nothing changes - the token is not consumed either, though it can confirm
/// nothing until the address is free again. That includes an account taking it at the same moment: the
/// unique index on the normalized email refuses the second write, and that refusal is answered the same way.
/// </para>
/// </remarks>
sealed class ConfirmEmailChangeEndpoint(ITokenService tokenService,
                                        ISessionRevocationService sessionRevocationService,
                                        IAccountLockoutService accountLockoutService,
                                        IAuditRecorder auditRecorder,
                                        AppDbContext dbContext)
    : Endpoint<ConfirmEmailChangeRequest, EmptyResponse>
{
    public override void Configure()
    {
        Post("confirm-email-change");
        Group<AccountGroup>();
        Options(x => x.RequireRateLimiting(RateLimitPolicies.AuthStrict));
        AllowAnonymous();
    }

    public override async Task HandleAsync(ConfirmEmailChangeRequest request, CancellationToken cancellationToken)
    {
        var token = await tokenService.GetTokenAsync(request.Token, TokenPurpose.EmailChange, cancellationToken);
        if (token is null || token.IsUsed)
        {
            this.ThrowError(ErrorCodes.InvalidToken);
        }
        if (!tokenService.ValidateToken(token))
        {
            this.ThrowError(ErrorCodes.TokenExpired);
        }

        var user = await dbContext.Users.FindAsync([token.UserId], cancellationToken);
        if (user?.PendingEmail is null || user.PendingEmailNormalized is null)
        {
            // No account, or no change pending any more: the token confirms nothing.
            this.ThrowError(ErrorCodes.InvalidToken);
        }

        // A token confirms only the address it was mailed to. One mailed to an address a newer request has
        // since replaced must not confirm the replacement, which its owner has not seen.
        var pendingEmailNormalized = user.PendingEmailNormalized;
        if (!string.Equals(token.Target, pendingEmailNormalized, StringComparison.Ordinal))
        {
            this.ThrowError(ErrorCodes.InvalidToken);
        }
        if (await dbContext.Users.AnyAsync(u => u.EmailNormalized == pendingEmailNormalized && u.Id != user.Id, cancellationToken))
        {
            this.ThrowError(ErrorCodes.EmailAlreadyExists);
        }

        await using (var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken))
        {
            if (!await tokenService.UseTokenAsync(token, cancellationToken))
            {
                this.ThrowError(ErrorCodes.InvalidToken);
            }

            user.Email = user.PendingEmail;
            user.IsEmailVerified = true;
            user.PendingEmail = null;
            user.SecurityStamp = Guid.NewGuid();
            try
            {
                using var emailChanged = auditRecorder.BeginEvent(user, AuditAction.EmailChangeConfirmed);
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException exception) when (IsEmailTaken(exception))
            {
                // Taken between the check above and this write; the transaction rolls back with the token.
                this.ThrowError(ErrorCodes.EmailAlreadyExists);
            }

            // The account's sign-in address changed hands to a proven mailbox, so a lockout earned under the old
            // one ends with it - in SQL, in the same transaction, rather than from the row loaded above.
            await accountLockoutService.ClearAsync(user.Id, cancellationToken);

            await transaction.CommitAsync(cancellationToken);
        }

        await sessionRevocationService.RevokeNowOrLaterAsync(service => service.RevokeUserAsync(user.Id, CancellationToken.None));

        await Send.OkAsync(cancellationToken);
    }

    /// <summary>Whether a failed save was refused by a unique index on the account's email.</summary>
    private static bool IsEmailTaken(DbUpdateException exception)
        => exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "IX_Users_EmailNormalized" or "IX_Users_Email"
        };
}

/// <summary>
/// Request payload for confirming an email change, carrying the token mailed to the requested address.
/// </summary>
sealed class ConfirmEmailChangeRequest
{
    public string Token { get; set; } = null!;
}

/// <summary>
/// FluentValidation rules for <see cref="ConfirmEmailChangeRequest"/>, requiring a non-empty token.
/// </summary>
sealed class ConfirmEmailChangeValidator : Validator<ConfirmEmailChangeRequest>
{
    public ConfirmEmailChangeValidator()
    {
        RuleFor(x => x.Token).NotEmpty();
    }
}
