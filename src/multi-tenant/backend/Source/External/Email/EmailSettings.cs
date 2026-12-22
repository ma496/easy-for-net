using Backend.External.Network;
using Backend.Features.Settings.Core;

namespace Backend.External.Email;

/// <summary>
/// The SMTP server and sender outgoing email is delivered through - a setting (<c>Email</c>) the
/// platform and each tenant may override, whose default is the <c>EmailSettings</c> configuration
/// section when the deployment supplies it, else these initializers.
/// </summary>
public sealed class EmailSettings
{
    public string SmtpServer { get; set; } = "localhost";
    public int SmtpPort { get; set; } = 587;
    public string SmtpUsername { get; set; } = string.Empty;

    /// <summary>
    /// Never inherited apart from the server, port and user name it authenticates against: a layer that
    /// overrides any of them without supplying its own password resolves to none.
    /// </summary>
    [SecretSetting(nameof(SmtpServer), nameof(SmtpPort), nameof(SmtpUsername))]
    public string SmtpPassword { get; set; } = string.Empty;

    public string SenderEmail { get; set; } = "no-reply@localhost";
    public string SenderName { get; set; } = string.Empty;
}

/// <summary>
/// Rules every resolved <see cref="EmailSettings"/> must satisfy for mail to be deliverable at all, and
/// the one a tenant's own SMTP server must satisfy besides.
/// </summary>
/// <remarks>
/// Every tenant administrator holding <c>Settings.Update</c> chooses the server the API connects to, so a
/// server a tenant sets itself is refused with <c>emailSmtpServerNotAllowed</c> when it is internal on its
/// face (an internal IP literal, a single-label name such as <c>redis</c> or <c>localhost</c>, a reserved
/// suffix) or resolves to an internal address (<see cref="NetworkAddressGuard"/>). A name that does not
/// resolve is accepted: it reaches nothing now, and <see cref="EmailService"/> checks the address again
/// before it connects. The platform's server, and one a tenant inherits from it, is the operator's
/// configuration and is not checked - <c>localhost</c> is a fine development relay.
/// </remarks>
public sealed class EmailSettingsValidator : AbstractValidator<EmailSettings>
{
    public EmailSettingsValidator()
    {
        RuleFor(x => x.SmtpServer).NotEmpty().WithErrorCode(ErrorCodes.EmailSmtpServerRequired.Value);
        RuleFor(x => x.SmtpServer)
            .MustAsync(NotBeInternalForTenantAsync)
            .When(x => !string.IsNullOrWhiteSpace(x.SmtpServer))
            .WithErrorCode(ErrorCodes.EmailSmtpServerNotAllowed.Value);
        RuleFor(x => x.SmtpPort).InclusiveBetween(1, 65535).WithErrorCode(ErrorCodes.EmailSmtpPortInvalid.Value);
        RuleFor(x => x.SenderEmail)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithErrorCode(ErrorCodes.EmailSenderEmailInvalid.Value)
            .EmailAddress().WithErrorCode(ErrorCodes.EmailSenderEmailInvalid.Value);
    }

    /// <summary>Whether the server may stand: anything but a tenant's own choice passes, and that must not be internal.</summary>
    private static async Task<bool> NotBeInternalForTenantAsync(
        EmailSettings settings, string server, FluentValidation.ValidationContext<EmailSettings> context, CancellationToken cancellationToken)
    {
        var scope = SettingValidationScope.Of(context);
        if (scope is null || !scope.IsTenantOverride(nameof(EmailSettings.SmtpServer)))
        {
            return true;
        }

        var guard = scope.Services.GetRequiredService<NetworkAddressGuard>();
        return await guard.CheckAsync(server, cancellationToken) != HostAddressCheck.Internal;
    }
}

/// <summary>
/// Declares the <see cref="EmailSettings"/> setting, defaulted from the <c>EmailSettings</c>
/// configuration section.
/// </summary>
public sealed class EmailSettingsProvider : ISettingDefinitionProvider
{
    /// <summary>The name <see cref="EmailSettings"/> is registered, stored and addressed under.</summary>
    public const string EmailSettingName = "Email";

    /// <summary>The configuration section whose values stand in for the code default.</summary>
    public const string ConfigurationSection = "EmailSettings";

    public void Define(SettingDefinitionContext context)
    {
        context.Add<EmailSettings>(EmailSettingName, new EmailSettingsValidator()).FromConfiguration(ConfigurationSection);
    }
}
