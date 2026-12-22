using Backend.Features.FileManagement.Core;
using Backend.Features.Identity.Core;
using Backend.Features.Tenancy.Core;
using Backend.Features.Tenancy.Core.FeatureManagement;
using Backend.Middleware;

namespace Backend.Features.FileManagement.Endpoints.Files;

/// <summary>
/// This endpoint exposes a POST operation accepting a multipart file upload and
/// returning the unique filename under which the file was stored.
/// </summary>
/// <remarks>
/// Authentication is required - the endpoint declares no anonymous access, so an unauthenticated
/// caller is refused with the standard 401. That is not a policy decision so much as an arithmetic
/// one: every stored file is attributed either to a tenant or to an account, and an anonymous caller
/// has neither, so there would be nothing to attribute the upload to and nobody entitled to read it.
/// <para>
/// Usable with no tenant established, because it enforces the tenant rule itself rather than
/// escaping it. An account-owned upload - a profile image and the like - has to work while the caller
/// acts in any tenant or in none, so it cannot be behind the global requirement; a tenant-scoped
/// upload is instead refused here with <see cref="ErrorCodes.NoActiveTenant"/> when no tenant is
/// active, before the content is read, so a refused upload stores nothing.
/// </para>
/// <para>
/// A tenant-scoped upload stores the tenant's data, so it also needs <see cref="Allow.File_Upload"/>:
/// a caller without it is refused with the same 403 <see cref="ErrorCodes.PermissionDenied"/> a
/// declared permission answers with. The check is made here rather than in <see cref="Configure"/>
/// because the endpoint serves account-owned uploads too, and those need nothing beyond sign-in - every
/// account may set its own profile image. It follows the plan's <c>FileManagement.Enabled</c> check,
/// because a plan without file storage also takes the permission out of the session, and the plan is
/// the reason the caller should be told.
/// </para>
/// <para>
/// Every upload made while acting in a tenant - account-owned ones included - is held to that
/// tenant's plan: refused with <see cref="ErrorCodes.FeatureDisabled"/> when the plan does not include
/// file storage, and with <see cref="ErrorCodes.FeatureLimitExceeded"/> when the file is larger than
/// its <c>FileManagement.MaxFileSizeMb</c> allows. An upload made in platform scope is inside nobody's
/// plan and is held only to the deployment's own payload limit, which caps every upload in any case.
/// </para>
/// <para>
/// After the plan, every upload is held to the file types the scope it is made in allows (the
/// <c>Files</c> setting, <see cref="FileManagementSettings"/>): one with no extension, a denied or
/// unlisted extension, or content whose leading bytes do not match its extension is refused with
/// <see cref="ErrorCodes.FileTypeNotAllowed"/>, named <c>file</c>, and nothing is stored. The content
/// type recorded is the server's for the extension; the one the client sent is ignored.
/// </para>
/// </remarks>
sealed class FileUploadEndpoint(IFileService fileService,
                                ITenantContext tenantContext,
                                IFeatureChecker featureChecker,
                                ICurrentUserService currentUserService) : Endpoint<FileUploadRequest, FileUploadResponse>
{
    /// <summary>
    /// The unit <c>FileManagement.MaxFileSizeMb</c> is stated in.
    /// </summary>
    private const long BytesPerMegabyte = 1024 * 1024;

    public override void Configure()
    {
        Post("upload");
        Group<FileGroup>();
        Options(x => x.RequireRateLimiting(RateLimitPolicies.Upload));
        AllowFileUploads();
    }

    public override async Task<FileUploadResponse> ExecuteAsync(FileUploadRequest req, CancellationToken ct)
    {
        // Settled before the stream is opened, because a refused upload has to leave nothing behind:
        // no content in storage, and no record pointing at content.
        if (!req.AccountOwned && !HasActiveTenant())
        {
            this.ThrowError(ErrorCodes.NoActiveTenant);
        }

        if (HasActiveTenant())
        {
            await featureChecker.CheckEnabledAsync(FeatureNames.FileManagement_Enabled, ct);

            if (!req.AccountOwned && !currentUserService.HasPermission(Allow.File_Upload))
            {
                this.ThrowError(ErrorCodes.PermissionDenied, StatusCodes.Status403Forbidden);
            }

            var maxFileSizeMb = await featureChecker.GetAsync(FeatureNames.FileManagement_MaxFileSizeMb, long.MaxValue / BytesPerMegabyte, ct);
            if (req.File!.Length > maxFileSizeMb * BytesPerMegabyte)
            {
                throw new FeatureLimitExceededException(FeatureNames.FileManagement_MaxFileSizeMb, maxFileSizeMb);
            }
        }

        await using var stream = req.File!.OpenReadStream();
        string fileName;
        try
        {
            fileName = await fileService.UploadAsync(stream, req.File.FileName, req.AccountOwned, ct);
        }
        catch (FileTypeNotAllowedException)
        {
            this.ThrowError(x => x.File, ErrorCodes.FileTypeNotAllowed);
            throw;
        }

        var response = new FileUploadResponse
        {
            FileName = fileName
        };

        return response;
    }

    /// <summary>
    /// Reports whether this request acts in a tenant that a file can be attributed to. Platform
    /// scope, and the unresolved scope a request reaching here outside the tenant pipeline would
    /// carry, both answer no: neither names a tenant, and reading either as "no tenant needed" is
    /// exactly how a tenant-scoped file would end up belonging to nobody.
    /// </summary>
    /// <returns><see langword="true"/> when a tenant is active for this request.</returns>
    private bool HasActiveTenant() => tenantContext.IsResolved && tenantContext.CurrentTenantId is not null;
}

/// <summary>
/// Request payload for <see cref="FileUploadEndpoint"/>, containing the uploaded
/// file as a multipart form part together with how it is to be attributed.
/// </summary>
public sealed class FileUploadRequest
{
    public IFormFile? File { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the file belongs to the calling account rather than to
    /// the tenant's data - a profile image and the like. Such a file is attributed to no tenant and to
    /// the calling account, may be uploaded while acting in any tenant or in none, and is read back by
    /// its owner alone. The default, <see langword="false"/>, attributes the file to the tenant active
    /// at the time of upload, which is then the only tenant it can ever be read in.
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
/// Response from <see cref="FileUploadEndpoint"/>, returning the unique filename
/// under which the uploaded file was stored.
/// </summary>
public sealed class FileUploadResponse
{
    public string FileName { get; set; } = null!;
}
