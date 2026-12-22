namespace Backend.Permissions;

/// <summary>
/// Declares the permissions that guard the installation's own operational surfaces rather than any one
/// feature: today, opening the Hangfire dashboard.
/// </summary>
/// <remarks>
/// The group is platform-scoped: the background-job dashboard shows every tenant's jobs and their
/// arguments, so it is an operation on the platform rather than on any one tenant. A platform-scoped
/// permission is carried only by a session acting in no tenant (<c>SessionGrants</c>), can never be
/// granted through a tenant role, and reaches the seeded platform administrator role through the
/// startup reconciliation that grants that role every platform-scoped permission.
/// </remarks>
public class AdministrationPermissionsProvider : IPermissionDefinitionProvider
{
    public string GroupName => "Administration";

    public void Define(PermissionDefinitionContext context)
    {
        // Declared platform-scoped at the group, so an operational permission added beside it later
        // inherits the scope rather than silently landing in the tenant tier.
        var hangfirePermissions = context.AddPermission("Hangfire", "Hangfire", PermissionScope.Platform);
        hangfirePermissions.AddChild(Allow.Hangfire_Dashboard, "Dashboard");
    }
}
