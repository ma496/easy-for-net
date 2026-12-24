namespace Backend.Features.Audit.Core;

/// <summary>
/// Declares the permission hierarchy for the Audit feature: reading the audit log.
/// </summary>
public class AuditPermissionsProvider : IPermissionDefinitionProvider
{
    public string GroupName => "Audit log";

    public void Define(PermissionDefinitionContext context)
    {
        var auditLogPermissions = context.AddPermission("AuditLogs", "Audit log");
        auditLogPermissions.AddChild(Allow.AuditLog_View, "View");
    }
}
