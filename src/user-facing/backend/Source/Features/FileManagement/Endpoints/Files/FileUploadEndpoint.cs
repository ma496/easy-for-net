using Backend.Features.FileManagement.Core;
using Backend.Features.Identity.Core;
using Backend.Middleware;

namespace Backend.Features.FileManagement.Endpoints.Files;

/// <summary>
/// This endpoint exposes a POST operation accepting a multipart file upload and
/// returning the identifier and unique filename under which the file was stored.
/// </summary>
/// <remarks>
/// Authentication is required. The size of an upload is bounded by <c>Payload:MaximumSize</c> alone,
/// which the request pipeline enforces before this handler runs. Its type is held to the <c>Files</c>
/// setting (<see cref="FileManagementSettings"/>): one with no extension, a denied or unlisted
/// extension, or content whose leading bytes do not match its extension is refused with
/// <see cref="ErrorCodes.FileTypeNotAllowed"/>, named <c>file</c>, and nothing is stored. The content
/// type recorded is the server's for the extension; the one the client sent is ignored.
/// <para>
/// An application file - one that is not account-owned, and that any signed-in caller may read - also
/// needs <see cref="Allow.File_Upload"/>: a caller without it is refused with the same 403
/// <see cref="ErrorCodes.PermissionDenied"/> a declared permission answers with, before the content is
/// read. The check is made here rather than in <see cref="Configure"/> because the endpoint serves
/// account-owned uploads too, and those need nothing beyond sign-in - every account may set its own
/// profile image.
/// </para>
/// </remarks>
sealed class FileUploadEndpoint(IFileService fileService,
                                ICurrentUserService currentUserService) : Endpoint<FileUploadRequest, FileUploadResponse>
{
    public override void Configure()
    {
        Post("upload");
        Group<FileGroup>();
        Options(x => x.RequireRateLimiting(RateLimitPolicies.Upload));
        AllowFileUploads();
    }

    public override async Task<FileUploadResponse> ExecuteAsync(FileUploadRequest req, CancellationToken ct)
    {
        if (!req.AccountOwned && !currentUserService.HasPermission(Allow.File_Upload))
        {
            this.ThrowError(ErrorCodes.PermissionDenied, StatusCodes.Status403Forbidden);
        }

        await using var stream = req.File!.OpenReadStream();
        UploadedFile uploaded;
        try
        {
            uploaded = await fileService.UploadAsync(stream, req.File.FileName, req.AccountOwned, ct);
        }
        catch (FileTypeNotAllowedException)
        {
            this.ThrowError(x => x.File, ErrorCodes.FileTypeNotAllowed);
            throw;
        }

        return new FileUploadResponse
        {
            Id = uploaded.Id,
            FileName = uploaded.FileName
        };
    }
}

/// <summary>
/// Request payload for <see cref="FileUploadEndpoint"/>, containing the uploaded
/// file as a multipart form part together with who it belongs to.
/// </summary>
public sealed class FileUploadRequest
{
    public IFormFile? File { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the file belongs to the calling account - a profile
    /// image and the like - and is read back by its owner alone. The default, <see langword="false"/>,
    /// stores an application file any signed-in caller may read.
    /// </summary>
    public bool AccountOwned { get; set; }
}

/// <summary>
/// This validator validates the <see cref="FileUploadRequest"/>.
/// </summary>
sealed class FileUploadValidator : Validator<FileUploadRequest>
{
    public FileUploadValidator()
    {
        RuleFor(x => x.File).NotEmpty();
    }
}

/// <summary>
/// Response from <see cref="FileUploadEndpoint"/>, returning the identifier of the stored file - what
/// another record references it by - and the unique filename the file endpoints address it by.
/// </summary>
public sealed class FileUploadResponse
{
    public Guid Id { get; set; }
    public string FileName { get; set; } = null!;
}
