using Hangfire;

namespace Backend.External.Email;

/// <summary>
/// Enqueues outgoing email messages onto the Hangfire job queue so that
/// delivery happens asynchronously off the request thread.
/// </summary>
/// <remarks>
/// <see cref="Enqueue"/> stores the subject and body verbatim as job arguments, readable in the job store,
/// its backups and the dashboard, so it never carries a token or a link that grants access. Mail that does
/// - sign-up verification, resend verification, password reset - goes through
/// <see cref="EnqueueAccountMail"/>, whose job generates the token and builds the body only when it runs.
/// </remarks>
public interface IEmailBackgroundJobs
{
    /// <summary>
    /// Schedules an email for asynchronous delivery via Hangfire, sent with the
    /// <see cref="EmailSettings"/> standing when the job runs. The subject and body are stored as job
    /// arguments, so they must never carry a token or a link that grants access - see
    /// <see cref="EnqueueAccountMail"/>.
    /// </summary>
    /// <param name="to">Recipient email address.</param>
    /// <param name="subject">Email subject line.</param>
    /// <param name="body">Email body content.</param>
    /// <param name="isHtml">Indicates whether the body is HTML; defaults to plain text.</param>
    /// <returns>The Hangfire job id.</returns>
    string Enqueue(string to, string subject, string body, bool isHtml = false);

    /// <summary>
    /// Schedules an account mail that carries a single-use token - a password-reset or verification link.
    /// Only the account, the kind and the origin are stored as job arguments; <see cref="IAccountMailJob"/>
    /// generates the token, builds the mail and sends it when the job runs.
    /// </summary>
    /// <param name="userId">The account the mail is about.</param>
    /// <param name="kind">Which mail to send.</param>
    /// <param name="origin">The web origin the mail's link starts from.</param>
    /// <returns>The Hangfire job id.</returns>
    string EnqueueAccountMail(Guid userId, AccountMailKind kind, string origin);
}

/// <summary>
/// Default <see cref="IEmailBackgroundJobs"/> implementation that delegates to Hangfire.
/// </summary>
[NoDirectUse]
public class EmailBackgroundJobs : IEmailBackgroundJobs
{
    /// <inheritdoc/>
    public string Enqueue(string to, string subject, string body, bool isHtml = false)
        => BackgroundJob.Enqueue<IEmailService>(service => service.SendEmailAsync(to, subject, body, isHtml));

    /// <inheritdoc/>
    public string EnqueueAccountMail(Guid userId, AccountMailKind kind, string origin)
        => BackgroundJob.Enqueue<IAccountMailJob>(job => job.SendAsync(userId, kind, origin));
}
