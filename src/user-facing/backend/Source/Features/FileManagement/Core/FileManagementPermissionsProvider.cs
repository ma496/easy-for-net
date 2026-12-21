namespace Backend.Features.FileManagement.Core;

/// <summary>
/// Defines the file-management permissions: storing an application file, and removing one. An
/// account-owned upload - a profile image - asks for no permission.
/// </summary>
public class FileManagementPermissionsProvider : IPermissionDefinitionProvider
{
    public string GroupName => "File Management";

    public void Define(PermissionDefinitionContext context)
    {
        var filesPermission = context.AddPermission("Files", "Files");
        filesPermission.AddChild(Allow.File_Upload, "Upload");
        filesPermission.AddChild(Allow.File_Delete, "Delete");
    }
}
