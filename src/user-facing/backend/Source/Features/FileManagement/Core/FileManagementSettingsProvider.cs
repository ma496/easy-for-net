using Backend.Features.Settings.Core;

namespace Backend.Features.FileManagement.Core;

/// <summary>
/// Declares the settings the FileManagement feature owns.
/// </summary>
public class FileManagementSettingsProvider : ISettingDefinitionProvider
{
    /// <summary>The name <see cref="FileManagementSettings"/> is registered, stored and addressed under.</summary>
    public const string FilesSettingName = "Files";

    public void Define(SettingDefinitionContext context)
    {
        context.Add<FileManagementSettings>(FilesSettingName, new FileManagementSettingsValidator());
    }
}
