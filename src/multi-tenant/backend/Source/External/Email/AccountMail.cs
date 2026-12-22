namespace Backend.External.Email;

/// <summary>
/// Which account mail <see cref="IAccountMailJob"/> builds and sends. Each kind names the token purpose it
/// issues, the address it is sent to, and its subject and body.
/// </summary>
/// <remarks>
/// A kind is all a job argument says about the mail: the token and the body holding it are produced only
/// when the job runs, so neither is ever written to the job store or shown on the dashboard. A new kind is
/// a new member here and a new case in the job.
/// </remarks>
public enum AccountMailKind
{
    /// <summary>A password-reset link, sent to the account's address.</summary>
    PasswordReset,

    /// <summary>An email-verification link, sent to the account's address while it is unverified.</summary>
    EmailVerification,

    /// <summary>
    /// A link confirming a requested change of the account's email, sent to the requested address (the
    /// account's pending email) while a change is pending.
    /// </summary>
    EmailChangeConfirmation,

    /// <summary>
    /// A notice that a change of the account's email was requested, naming the requested address, sent to
    /// the account's current address while the change is pending. It carries no token and no link.
    /// </summary>
    EmailChangeNotice
}

/// <summary>
/// The background job behind <see cref="IEmailBackgroundJobs.EnqueueAccountMail"/>: loads the account,
/// generates the single-use token the mail carries, builds the mail and sends it with the platform's
/// <see cref="EmailSettings"/>.
/// </summary>
/// <remarks>
/// Implemented by the Identity feature, which owns accounts and their tokens, and invoked by Hangfire in
/// a scope of its own with no tenant established. A retry after a failed send issues a fresh token; the
/// one it replaces was never delivered and expires unused.
/// </remarks>
public interface IAccountMailJob
{
    /// <summary>
    /// Builds and sends one account mail. An account that no longer exists, a verification mail for an
    /// account verified since it was enqueued, or an email-change mail for an account with no change
    /// pending any more, sends nothing.
    /// </summary>
    /// <param name="userId">The account the mail is about.</param>
    /// <param name="kind">Which mail to send.</param>
    /// <param name="origin">The web origin the mail's link starts from - not a secret.</param>
    Task SendAsync(Guid userId, AccountMailKind kind, string origin);
}
