using Backend.Features.Settings.Core;

namespace Backend.Features.Audit.Core;

/// <summary>
/// How long the audit log is kept, registered as the <c>AuditLog</c> setting by
/// <see cref="AuditLogSettingsProvider"/> and decided by the platform alone.
/// </summary>
public class AuditLogSettings
{
    /// <summary>The shortest retention period, in days.</summary>
    public const int MinRetentionDays = 30;

    /// <summary>The longest retention period, in days.</summary>
    public const int MaxRetentionDays = 3_650;

    /// <summary>
    /// How many days an entry is kept before <see cref="IAuditRetentionService"/> deletes it for good.
    /// It covers every tenant's log, and is platform-only so that no tenant can shorten its own history.
    /// </summary>
    [PlatformSetting]
    public int RetentionDays { get; set; } = 180;
}

/// <summary>Rules every resolved <see cref="AuditLogSettings"/> must satisfy.</summary>
sealed class AuditLogSettingsValidator : AbstractValidator<AuditLogSettings>
{
    public AuditLogSettingsValidator()
    {
        RuleFor(x => x.RetentionDays)
            .InclusiveBetween(AuditLogSettings.MinRetentionDays, AuditLogSettings.MaxRetentionDays)
            .WithErrorCode(ErrorCodes.AuditLogRetentionInvalid.Value);
    }
}
