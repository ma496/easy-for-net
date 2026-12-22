using System.Net;
using Backend.Attributes;
using Backend.External.Email;

namespace Backend.Features.Identity.Core;

/// <summary>
/// Default <see cref="IAccountMailJob"/>: what Hangfire runs for
/// <see cref="IEmailBackgroundJobs.EnqueueAccountMail"/>. The token is generated here, when the job runs,
/// so it exists only as its hash in the <c>Tokens</c> table and in the delivered mail - never in the job's
/// stored arguments.
/// </summary>
/// <remarks>
/// The job runs outside any request, with no tenant scope. Nothing it touches needs one: an account and its
/// tokens belong to no tenant, and the mail is sent with the platform's settings, named explicitly
/// (<see cref="IEmailService.SendEmailAsync(Guid?, string, string, string, bool)"/> with
/// <see langword="null"/>), never the ambient scope's.
/// </remarks>
[NoDirectUse]
public class AccountMailJob(IUserService userService, ITokenService tokenService, IEmailService emailService) : IAccountMailJob
{
    /// <inheritdoc/>
    public async Task SendAsync(Guid userId, AccountMailKind kind, string origin)
    {
        // Only the addresses the mail may go to or name, and whether the account is already verified.
        var user = await userService.Users()
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.Email, u.IsEmailVerified, u.PendingEmail, u.PendingEmailNormalized })
            .FirstOrDefaultAsync();
        if (user is null)
        {
            return;
        }

        switch (kind)
        {
            case AccountMailKind.PasswordReset:
            {
                var token = await tokenService.GenerateTokenAsync(userId, TokenPurpose.PasswordReset);
                await emailService.SendEmailAsync(null, user.Email, "Reset Password",
                    @$"
            <div>
                <p>Click the link below to reset your password:</p>
                <a href=""{origin}/reset-password?token={token.Value}"">Reset Password</a>
            </div>", true);
                break;
            }

            case AccountMailKind.EmailVerification:
            {
                // Verified since the mail was asked for: a link would verify nothing.
                if (user.IsEmailVerified)
                {
                    return;
                }

                var token = await tokenService.GenerateTokenAsync(userId, TokenPurpose.EmailVerification);
                await emailService.SendEmailAsync(null, user.Email, "Verify Email",
                    @$"
            <div>
                <p>Click the link below to verify your email:</p>
                <a href=""{origin}/verify-email?token={token.Value}"">Verify Email</a>
            </div>", true);
                break;
            }

            case AccountMailKind.EmailChangeConfirmation:
            {
                // The change was confirmed or replaced since the mail was asked for: the address read here is
                // the one standing now, and a link to a change no longer pending would confirm nothing.
                if (user.PendingEmail is null || user.PendingEmailNormalized is null)
                {
                    return;
                }

                // The token is bound to the address it is mailed to: should a newer request replace the
                // pending address between the read above and this insert, the token confirms nothing, rather
                // than letting this address confirm the newer one.
                var token = await tokenService.GenerateTokenAsync(userId, TokenPurpose.EmailChange, user.PendingEmailNormalized);
                await emailService.SendEmailAsync(null, user.PendingEmail, "Confirm Email Change",
                    @$"
            <div>
                <p>Click the link below to confirm this address as your account's new email:</p>
                <a href=""{origin}/confirm-email-change?token={token.Value}"">Confirm Email Change</a>
            </div>", true);
                break;
            }

            case AccountMailKind.EmailChangeNotice:
            {
                if (user.PendingEmail is null)
                {
                    return;
                }

                // No token and no link: the notice only tells the current address what was asked. The
                // requested address is the caller's own input, so it is encoded before it goes into HTML.
                await emailService.SendEmailAsync(null, user.Email, "Email Change Requested",
                    @$"
            <div>
                <p>A change of your account's email to {WebUtility.HtmlEncode(user.PendingEmail)} was requested.</p>
                <p>If you did not ask for this, change your password.</p>
            </div>", true);
                break;
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown account mail kind.");
        }
    }
}
