namespace Backend.Features.FileManagement.Core;

/// <summary>
/// Which file types may be uploaded, registered as the <c>Files</c> setting by
/// <see cref="FileManagementSettingsProvider"/> and resolved per tenant - the tenant's own override, then
/// the platform's, then the default below.
/// </summary>
/// <remarks>
/// A tenant may narrow or widen the list, but never past <see cref="FileTypePolicy.DeniedExtensions"/>:
/// the validator refuses a list naming a denied extension, and an upload is refused for one regardless.
/// The list is one property, so a tenant that overrides it replaces the platform's list whole.
/// </remarks>
public class FileManagementSettings
{
    /// <summary>
    /// The extensions an upload may have, each lowercase with no dot (<c>png</c>, not <c>.PNG</c>).
    /// An uploaded file's extension is compared case-insensitively against it.
    /// </summary>
    public List<string> AllowedExtensions { get; set; } = [.. FileTypePolicy.DefaultAllowedExtensions];
}

/// <summary>
/// Rules every resolved <see cref="FileManagementSettings"/> must satisfy: a list, whose every entry is a
/// plain lowercase extension and none of them on the deny list.
/// </summary>
sealed class FileManagementSettingsValidator : AbstractValidator<FileManagementSettings>
{
    public FileManagementSettingsValidator()
    {
        RuleFor(x => x.AllowedExtensions).NotNull().WithErrorCode(ErrorCodes.FileExtensionInvalid.Value);
        RuleForEach(x => x.AllowedExtensions)
            .Cascade(CascadeMode.Stop)
            .Must(FileTypePolicy.IsWellFormed).WithErrorCode(ErrorCodes.FileExtensionInvalid.Value)
            .Must(extension => !FileTypePolicy.DeniedExtensions.Contains(extension)).WithErrorCode(ErrorCodes.FileExtensionDenied.Value);
    }
}
