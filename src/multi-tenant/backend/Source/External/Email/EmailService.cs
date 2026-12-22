using Backend.External.Network;
using Backend.Features.Settings.Core;
using Backend.Features.Tenancy.Core;

namespace Backend.External.Email;

/// <summary>
/// Sends transactional email on behalf of the application, through the SMTP server the
/// <see cref="EmailSettings"/> resolved for the tenant it is sent for describe.
/// </summary>
public interface IEmailService
{
    /// <summary>
    /// Sends a single email message with the <see cref="EmailSettings"/> of the acting scope - the tenant
    /// the request or job acts in, or the platform in platform scope or when no scope is established.
    /// </summary>
    /// <param name="to">Recipient email address.</param>
    /// <param name="subject">Email subject line.</param>
    /// <param name="body">Email body content.</param>
    /// <param name="isHtml">Indicates whether the body is HTML; defaults to plain text.</param>
    Task SendEmailAsync(string to, string subject, string body, bool isHtml = false);

    /// <summary>
    /// Sends a single email message with the <see cref="EmailSettings"/> of an explicit target - what a
    /// background job calls, since a job runs in no scope and carries its tenant as an argument.
    /// </summary>
    /// <param name="tenantId">The tenant whose settings apply, or <see langword="null"/> for the platform's.</param>
    /// <param name="to">Recipient email address.</param>
    /// <param name="subject">Email subject line.</param>
    /// <param name="body">Email body content.</param>
    /// <param name="isHtml">Indicates whether the body is HTML; defaults to plain text.</param>
    Task SendEmailAsync(Guid? tenantId, string to, string subject, string body, bool isHtml = false);
}

/// <summary>
/// Default <see cref="IEmailService"/> implementation: resolves <see cref="EmailSettings"/> at send
/// time - so a job retried after a settings change uses the settings standing when it runs - and hands
/// the message to <see cref="IEmailTransport"/>.
/// </summary>
/// <remarks>
/// The scope-less overload falls back to the platform's settings when no scope has been established,
/// rather than refusing: a job enqueued through it before the tenant became a job argument runs in a
/// Hangfire worker with no scope, and must still send.
/// <para>
/// Sending for a tenant whose SMTP server is not the platform's - one its administrator chose - checks
/// the server again right before connecting (<see cref="NetworkAddressGuard"/>), since a name accepted
/// when it was saved may since have been re-pointed at an internal address (DNS rebinding): only a server
/// found <see cref="HostAddressCheck.Public"/> is connected to, and anything else - internal, or a name
/// that does not resolve - throws <see cref="SmtpServerNotAllowedException"/> and sends nothing. The SMTP
/// client resolves the name once more as it connects, so a resolver answering differently within that
/// moment is not caught; pinning the connection to the checked address would need a transport that
/// separates the address it dials from the name it validates TLS against.
/// </para>
/// </remarks>
[NoDirectUse]
public class EmailService(
    ISettingProvider settingProvider,
    IEmailTransport transport,
    ITenantContext tenantContext,
    NetworkAddressGuard addressGuard) : IEmailService
{
    /// <inheritdoc/>
    public Task SendEmailAsync(string to, string subject, string body, bool isHtml = false)
        => SendEmailAsync(tenantContext.IsResolved ? tenantContext.CurrentTenantId : null, to, subject, body, isHtml);

    /// <inheritdoc/>
    public async Task SendEmailAsync(Guid? tenantId, string to, string subject, string body, bool isHtml = false)
    {
        var settings = await settingProvider.GetAsync<EmailSettings>(tenantId);
        if (tenantId is { } tenant)
        {
            await EnsureTenantServerIsPublicAsync(tenant, settings.SmtpServer);
        }

        await transport.SendAsync(settings, new EmailMessage(to, subject, body, isHtml));
    }

    /// <summary>
    /// Refuses a tenant's own SMTP server unless every address it stands for is public; the platform's
    /// server, which a tenant without an override of its own inherits, is the operator's and passes.
    /// </summary>
    private async Task EnsureTenantServerIsPublicAsync(Guid tenantId, string server)
    {
        var platform = await settingProvider.GetAsync<EmailSettings>((Guid?)null);
        if (string.Equals(InternalAddress.Normalize(server), InternalAddress.Normalize(platform.SmtpServer), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (await addressGuard.CheckAsync(server) != HostAddressCheck.Public)
        {
            throw new SmtpServerNotAllowedException(tenantId, server);
        }
    }
}

/// <summary>
/// Thrown when mail for a tenant would be sent through an SMTP server that is, or now resolves to, an
/// internal address, or that does not resolve at all. Nothing is sent; a Hangfire job retries and fails
/// the same way until the tenant's server is corrected.
/// </summary>
public sealed class SmtpServerNotAllowedException(Guid tenantId, string server)
    : InvalidOperationException($"The SMTP server '{server}' of tenant {tenantId} is not a public address; the message was not sent.")
{
    /// <summary>The tenant whose settings named the server.</summary>
    public Guid TenantId { get; } = tenantId;
}
