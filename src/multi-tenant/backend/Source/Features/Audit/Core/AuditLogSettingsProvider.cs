using Backend.Features.Settings.Core;

namespace Backend.Features.Audit.Core;

/// <summary>
/// Declares the settings the Audit feature owns.
/// </summary>
public class AuditLogSettingsProvider : ISettingDefinitionProvider
{
    /// <summary>The name <see cref="AuditLogSettings"/> is registered, stored and addressed under.</summary>
    public const string AuditLogSettingName = "AuditLog";

    public void Define(SettingDefinitionContext context)
    {
        context.Add<AuditLogSettings>(AuditLogSettingName, new AuditLogSettingsValidator());
    }
}
