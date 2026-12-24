using Backend.Features.Audit.Core;
using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Sessions;

namespace Backend.Features.Identity.Endpoints.Account;

/// <summary>
/// Authenticated POST endpoint that changes the current user's password after verifying the
/// existing one.
/// </summary>
/// <remarks>
/// Usable with no tenant established, because changing one's own password is account
/// self-service: it acts on the account rather than on any tenant's data, so it stays usable while
/// the caller acts in any tenant or in none.
/// <para>
/// Once the new password is saved, every other session of the account ends - its access token answers
/// 401 and its refresh token is refused - so whoever held the old password is locked out. The session
/// making the change is kept, so the person changing it is not signed out by doing so.
/// </para>
/// </remarks>
sealed class ChangePasswordEndpoint(AppDbContext dbContext,
                                    ICurrentUserService currentUserService,
                                    IUserService userService,
                                    ISessionRevocationService sessionRevocationService,
                                    IAuthTokenService authTokenService,
                                    IAuditRecorder auditRecorder)
    : Endpoint<ChangePasswordRequest, EmptyResponse>
{
    public override void Configure()
    {
        Post("change-password");
        Group<AccountGroup>();
    }

    public override async Task HandleAsync(ChangePasswordRequest request, CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetCurrentUserId();
        var user = await dbContext.Users.FindAsync([userId], cancellationToken);
        if (user is null)
        {
            await Send.NotFoundAsync(cancellationToken);
            return;
        }
        var verified = await userService.ValidatePasswordAsync(user, request.CurrentPassword);
        if (!verified)
        {
            this.ThrowError(x => x.CurrentPassword, ErrorCodes.InvalidCurrentPassword);
            return;
        }
        using (auditRecorder.BeginEvent(user, AuditAction.PasswordChanged))
        {
            await userService.UpdatePasswordAsync(user, request.NewPassword);
        }

        if (SessionClaims.ReadSessionId(User) is { } currentSessionId)
        {
            await sessionRevocationService.RevokeNowOrLaterAsync(service => service.RevokeUserExceptAsync(user.Id, currentSessionId, CancellationToken.None));

            // The change rotated the account's security stamp, which refuses every refresh token issued
            // before it and every switch made from a session minted before it - this session's too, unless its
            // row and its record are moved onto the new stamp.
            // The password is saved by now, so a store that cannot be reached is no failure of the change: the rows
            // are moved first, so the session renews, and its renewal carries the new stamp.
            try
            {
                await authTokenService.RestampSessionAsync(user.Id, currentSessionId, user.SecurityStamp, CancellationToken.None);
            }
            catch (SessionStoreUnavailableException exception)
            {
                Logger.LogWarning(exception, "The session a password was changed from could not be moved onto the account's new security stamp.");
            }
        }
        else
        {
            await sessionRevocationService.RevokeNowOrLaterAsync(service => service.RevokeUserAsync(user.Id, CancellationToken.None));
        }
        await Send.OkAsync(cancellationToken);
    }
}

/// <summary>
/// Request payload for changing a password, containing the current and new password values.
/// </summary>
sealed class ChangePasswordRequest
{
    public string CurrentPassword { get; set; } = null!;
    public string NewPassword { get; set; } = null!;
}

/// <summary>
/// FluentValidation rules for <see cref="ChangePasswordRequest"/>, enforcing presence of
/// the current password and a minimum/maximum length for the new password.
/// </summary>
sealed class ChangePasswordValidator : Validator<ChangePasswordRequest>
{
    public ChangePasswordValidator()
    {
        RuleFor(x => x.CurrentPassword).NotEmpty();
        RuleFor(x => x.NewPassword).NotEmpty().MinimumLength(8).MaximumLength(50);
    }
}

