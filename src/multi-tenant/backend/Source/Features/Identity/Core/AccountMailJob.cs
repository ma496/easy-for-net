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
        // Only the address the mail goes to and whether the account is already verified.
        var user = await userService.Users()
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.Email, u.IsEmailVerified })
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

            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown account mail kind.");
        }
    }
}
