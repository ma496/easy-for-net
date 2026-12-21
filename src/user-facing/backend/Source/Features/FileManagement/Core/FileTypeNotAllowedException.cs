namespace Backend.Features.FileManagement.Core;

/// <summary>
/// Thrown by <see cref="IFileService.UploadAsync"/> before anything is stored, when the file's type may
/// not be uploaded: it has no extension, its extension is denied or not in the resolved
/// <see cref="FileManagementSettings.AllowedExtensions"/>, or its leading bytes do not carry the
/// signature its extension promises. An endpoint answers it with <see cref="ErrorCodes.FileTypeNotAllowed"/>.
/// </summary>
/// <param name="extension">The upload's normalized extension, empty when it had none.</param>
[AllowOutside]
public sealed class FileTypeNotAllowedException(string extension)
    : Exception($"A file of type '{extension}' may not be uploaded here.")
{
    /// <summary>The upload's normalized extension, empty when it had none.</summary>
    public string Extension { get; } = extension;
}
