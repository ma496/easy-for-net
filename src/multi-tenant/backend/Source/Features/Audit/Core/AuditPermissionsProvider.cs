namespace Backend.Features.Audit.Core;

/// <summary>
/// Declares the permission hierarchy for the Audit feature: reading the audit log.
/// </summary>
/// <remarks>
/// Exercisable in either scope: the platform's log in platform scope, the tenant's own inside a tenant. It
/// requires no feature, because who changed what is not something a plan withholds.
/// </remarks>
public class AuditPermissionsProvider : IPermissionDefinitionProvider
{
    public string GroupName => "Audit log";

    public void Define(PermissionDefinitionContext context)
    {
        var auditLogPermissions = context.AddPermission("AuditLogs", "Audit log", PermissionScope.Both);
        auditLogPermissions.AddChild(Allow.AuditLog_View, "View");
    }
}
