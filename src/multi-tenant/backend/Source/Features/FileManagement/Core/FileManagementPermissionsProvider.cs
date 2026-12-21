namespace Backend.Features.FileManagement.Core;

/// <summary>
/// Defines the file-management permissions: storing a file as a tenant's data, and removing one.
/// </summary>
/// <remarks>
/// <see cref="Allow.File_Delete"/> is exercisable in either scope: files belong to the tenant they were
/// uploaded in, and a platform account acting in no tenant administers the ones that belong to none.
/// <see cref="Allow.File_Upload"/> is <see cref="PermissionScope.Tenant"/>: it governs only the files
/// that become a tenant's data, which cannot be uploaded outside a tenant at all. An account-owned
/// upload - a profile image - asks for no permission.
/// </remarks>
public class FileManagementPermissionsProvider : IPermissionDefinitionProvider
{
    public string GroupName => "File Management";

    public void Define(PermissionDefinitionContext context)
    {
        // Declared on the group rather than the leaf: file storage is sold as one thing, and
        // restating the condition on each permission beneath it would only invite the two to disagree.
        var filesPermission = context.AddPermission("Files", "Files", PermissionScope.Both)
                                     .RequireFeatures(FeatureNames.FileManagement_Enabled);
        filesPermission.AddChild(Allow.File_Upload, "Upload", PermissionScope.Tenant);
        filesPermission.AddChild(Allow.File_Delete, "Delete");
    }
}
