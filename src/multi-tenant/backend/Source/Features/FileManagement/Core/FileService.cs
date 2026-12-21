using Backend.Features.Tenancy.Core;
using Backend.Features.FileManagement.Core.Entities;
using Backend.Features.Identity.Core;
using Backend.Features.Settings.Core;

namespace Backend.Features.FileManagement.Core;

/// <summary>
/// Application-level service for uploading, downloading, and deleting files. Acts as a
/// thin coordinator over an <see cref="IStorageProvider"/>, adding concerns such as
/// unique filename generation and, above all, attribution: every upload is recorded as a
/// <see cref="StoredFile"/> naming either the tenant it was uploaded in or the account that owns
/// it, and every later read or delete is judged against that record rather than against the name
/// the caller supplied. A stored file name is therefore only an address, never a permission:
/// knowing or guessing one yields nothing that is not attributed to the caller's own tenant or
/// account.
/// </summary>
[AllowOutside]
public interface IFileService
{
    /// <summary>
    /// Persists the supplied stream and returns a unique filename under which it was saved,
    /// recording the file's attribution alongside it.
    /// </summary>
    /// <param name="stream">The content to upload.</param>
    /// <param name="fileName">
    /// The original filename, whose extension decides the file's type: whether it may be uploaded at
    /// all, the signature its content must carry, and the content type recorded for it - which is the
    /// server's, never one a client claims.
    /// </param>
    /// <param name="accountOwned">
    /// <see langword="true"/> for a file that belongs to the caller's account rather than to a
    /// tenant's data - a profile image and the like. Such a file is attributed to no tenant and to
    /// the calling account, and its owner reads it while acting in any tenant or in none.
    /// <see langword="false"/>, the default, attributes the file to the tenant active at the time
    /// of upload, which is then the only tenant it can ever be read in.
    /// </param>
    /// <param name="cancellationToken">Token used to cancel the asynchronous operation.</param>
    /// <returns>The unique filename assigned to the stored file.</returns>
    /// <remarks>
    /// Attribution and the file's type are settled before a single byte is written, so a refused upload
    /// stores nothing. The type is held to the <see cref="FileManagementSettings"/> the request's scope
    /// resolves - the acting tenant's, or the platform's in platform scope.
    /// A tenant-scoped upload with no tenant active is a programming error here rather than a user
    /// error: the endpoint refuses that request first, with the defined "no active tenant" code, so
    /// reaching this method without a tenant means the caller skipped that check.
    /// </remarks>
    /// <exception cref="FileTypeNotAllowedException">
    /// The file has no extension, its extension is denied or not allowed in this scope, or its leading
    /// bytes do not carry the signature its extension promises.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The upload is tenant-scoped and the active scope names no tenant.
    /// </exception>
    /// <exception cref="TenantScopeNotEstablishedException">
    /// The upload is tenant-scoped and no scope has been established at all.
    /// </exception>
    /// <exception cref="UserIdNullException">
    /// The upload is account-owned and there is no authenticated account to own it.
    /// </exception>
    Task<string> UploadAsync(Stream stream, string fileName, bool accountOwned = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves the stored file's attribution against the caller and, when that grants access,
    /// returns its content stream and content type. The returned result always says why access was
    /// or was not granted, so a caller can tell a file that does not exist from one that exists but
    /// belongs elsewhere, and report each of them differently.
    /// </summary>
    /// <param name="fileName">The unique filename returned from a prior upload.</param>
    /// <param name="cancellationToken">Token used to cancel the asynchronous operation.</param>
    /// <returns>
    /// A result carrying <see cref="FileAccessStatus.Granted"/> together with the content, or the
    /// status that describes the refusal and no content.
    /// </returns>
    Task<FileDownloadResult> DownloadAsync(string fileName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves the stored file's attribution against the caller exactly as a download does and,
    /// when that grants access, removes both the attribution record and the content from storage.
    /// A file attributed elsewhere is left untouched and the refusal is reported instead.
    /// </summary>
    /// <param name="fileName">The unique filename of the file to delete.</param>
    /// <param name="cancellationToken">Token used to cancel the asynchronous operation.</param>
    /// <returns>The status describing whether the file was deleted, and if not, why not.</returns>
    Task<FileDeleteResult> DeleteAsync(string fileName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether a stored file is account-owned by the given account: recorded under that name,
    /// attributed to no tenant and owned by <paramref name="userId"/>. This is the test for a file
    /// another feature keeps as the account's own - a profile image above all - because a tenant's
    /// file or another account's is never the caller's to adopt, nor to delete when it is replaced.
    /// </summary>
    /// <param name="fileName">The stored file name.</param>
    /// <param name="userId">The account the file must belong to.</param>
    /// <param name="cancellationToken">Token used to cancel the asynchronous operation.</param>
    /// <returns>
    /// <see langword="true"/> only for a file account-owned by <paramref name="userId"/>; an unknown
    /// name, a tenant's file and another account's file all answer <see langword="false"/>.
    /// </returns>
    Task<bool> IsOwnedByAccountAsync(string fileName, Guid userId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Default <see cref="IFileService"/> implementation. It delegates the bytes to an
/// <see cref="IStorageProvider"/>, which knows nothing about tenants, and keeps the whole
/// attribution question here: an upload writes a <see cref="StoredFile"/> row naming the tenant or
/// the owning account, and a download or delete finds that row across every tenant first and then
/// decides whether this caller may have it. The physical layout of storage is deliberately left
/// flat, so swapping the provider changes nothing about who can read what.
/// </summary>
[NoDirectUse]
public class FileService(
    IStorageProvider storageProvider,
    AppDbContext dbContext,
    ITenantContext tenantContext,
    ICurrentUserService currentUserService,
    ISettingProvider settingProvider) : IFileService
{
    /// <summary>
    /// The extension of an uploaded file's original name, read the same on every OS: only what follows
    /// the last <c>/</c> or <c>\</c> counts as the name, since a browser may send a Windows path that
    /// Linux and macOS would otherwise read as one name, and the stored name built from it must hold
    /// no separator. Only a dot and up to <see cref="MaxExtensionLength"/> ASCII letters or digits is
    /// kept; any other extension is dropped.
    /// </summary>
    internal static string ExtensionOf(string fileName)
    {
        var extension = Path.GetExtension(fileName[(fileName.LastIndexOfAny(['/', '\\']) + 1)..]);
        // a plain extension only: a character one OS refuses in a file name (Windows: ':' opens an
        // alternate data stream, '?', '*', '|', ...) or a very long one would make the same upload
        // work on one OS and fail on another, so anything else stores the file with no extension
        return extension.Length is > 1 and <= MaxExtensionLength + 1 && extension[1..].All(char.IsAsciiLetterOrDigit)
            ? extension
            : string.Empty;
    }

    /// <summary>The longest extension, after its dot, a stored file name keeps.</summary>
    internal const int MaxExtensionLength = FileTypePolicy.MaxExtensionLength;

    /// <summary>
    /// The extension of an uploaded file's name in the form the <c>Files</c> setting lists it -
    /// lowercase with no dot - or an empty string when the name has no extension a stored name keeps.
    /// </summary>
    /// <param name="fileName">The name the client submitted.</param>
    /// <returns>The normalized extension, or an empty string.</returns>
    private static string NormalizedExtensionOf(string fileName)
    {
        var extension = ExtensionOf(fileName);
        return extension.Length == 0 ? string.Empty : extension[1..].ToLowerInvariant();
    }

    /// <summary>
    /// Checks the file's type, generates a unique filename based on a GUID plus the original extension
    /// in lowercase, records the file's attribution and the server's content type for it, and delegates
    /// persistence of the content to the storage provider.
    /// </summary>
    public async Task<string> UploadAsync(Stream stream, string fileName, bool accountOwned = false, CancellationToken cancellationToken = default)
    {
        // Attribution is settled before anything is written: an upload that may not be attributed
        // fails here, with no orphaned bytes left in storage.
        var tenantId = accountOwned ? null : (Guid?)RequireActiveTenantId();
        var ownerUserId = accountOwned ? RequireCurrentUserId() : (Guid?)null;

        // So is the file's type, from its extension and its leading bytes, never from the type the
        // client claims: a refused type leaves nothing behind either.
        var extension = NormalizedExtensionOf(fileName);
        var settings = await settingProvider.GetAsync<FileManagementSettings>(cancellationToken);
        if (!FileTypePolicy.IsAllowed(extension, settings.AllowedExtensions))
        {
            throw new FileTypeNotAllowedException(extension);
        }

        var content = await CheckSignatureAsync(stream, extension, cancellationToken);

        var storedName = $"{Guid.NewGuid()}.{extension}";
        var storedFile = new StoredFile
        {
            TenantId = tenantId,
            OwnerUserId = ownerUserId,
            FileName = storedName,
            OriginalFileName = fileName,
            ContentType = FileServingPolicy.ContentTypeOf(storedName)
        };

        await storageProvider.SaveAsync(content, storedFile.FileName, storedFile.ContentType);

        try
        {
            await PersistAsync(storedFile, accountOwned, cancellationToken);
        }
        catch
        {
            // Left tracked as added, the record that just failed to save would be retried by the
            // next save on this context - and an account-owned one, saved outside platform scope
            // that time, would be stamped with the active tenant and quietly become its data. Drop
            // it first, so the failure ends here rather than resurfacing attributed to a tenant.
            dbContext.Entry(storedFile).State = EntityState.Detached;

            // The record is what grants access, so content stored without one is unreachable
            // forever. Remove it rather than leave it behind, then let the failure surface. The
            // removal is best-effort on purpose: the caller needs the reason the upload failed, and
            // a failure to tidy up after it must not take that reason's place.
            try
            {
                await storageProvider.DeleteAsync(storedFile.FileName);
            }
            catch
            {
                // Ignored - see above. The orphaned content is unreachable, never served.
            }

            throw;
        }

        return storedFile.FileName;
    }

    /// <summary>
    /// Resolves the file's attribution and, when access is granted, retrieves its content stream
    /// and the content type recorded at upload time. A record whose content has gone missing from
    /// storage answers as a missing file rather than as an empty one.
    /// </summary>
    public async Task<FileDownloadResult> DownloadAsync(string fileName, CancellationToken cancellationToken = default)
    {
        var (status, storedFile) = await ResolveAsync(fileName, tracked: false, cancellationToken);
        if (storedFile is null)
        {
            return new FileDownloadResult { Status = status };
        }

        var content = await storageProvider.GetAsync(storedFile.FileName);
        if (content is null)
        {
            return new FileDownloadResult { Status = FileAccessStatus.NotFound };
        }

        return new FileDownloadResult
        {
            Status = FileAccessStatus.Granted,
            Content = content,
            FileName = storedFile.FileName,
            OriginalFileName = storedFile.OriginalFileName
        };
    }

    /// <summary>
    /// Resolves the file's attribution and, when access is granted, removes the record and then the
    /// content. Anything else is refused and left exactly as it was.
    /// </summary>
    public async Task<FileDeleteResult> DeleteAsync(string fileName, CancellationToken cancellationToken = default)
    {
        var (status, storedFile) = await ResolveAsync(fileName, tracked: true, cancellationToken);
        if (storedFile is null)
        {
            return new FileDeleteResult { Status = status };
        }

        // The record goes first. While it exists the file is reachable, so a failure between the
        // two steps leaves a readable file rather than an attribution pointing at nothing.
        dbContext.StoredFiles.Remove(storedFile);
        await dbContext.SaveChangesAsync(cancellationToken);

        await storageProvider.DeleteAsync(storedFile.FileName);

        return new FileDeleteResult { Status = FileAccessStatus.Granted };
    }

    /// <summary>
    /// Looks the record up across every tenant, since an account-owned file names none, and answers
    /// whether it names no tenant and the given owner.
    /// </summary>
    public async Task<bool> IsOwnedByAccountAsync(string fileName, Guid userId, CancellationToken cancellationToken = default)
        => await dbContext.StoredFiles
            .AcrossAllTenants()
            .AnyAsync(f => f.FileName == fileName && f.TenantId == null && f.OwnerUserId == userId, cancellationToken);

    /// <summary>
    /// Finds the record for a stored file name and decides whether this caller, acting in the
    /// tenant they are acting in, may have it. The record is looked up across every tenant on
    /// purpose: the tenant query filter would turn another tenant's file into a missing one, and
    /// telling those two apart is the whole point of recording attribution.
    /// </summary>
    /// <param name="fileName">The stored file name the request supplied.</param>
    /// <param name="tracked">
    /// <see langword="true"/> when the caller goes on to remove the record, which needs the whole
    /// entity tracked; <see langword="false"/> reads, untracked, only the columns access is judged
    /// on and a download serves.
    /// </param>
    /// <param name="cancellationToken">Token used to cancel the asynchronous operation.</param>
    /// <returns>
    /// The verdict, together with the record when - and only when - access is granted, so that no
    /// refused path can accidentally reach the file it was refused.
    /// </returns>
    /// <exception cref="TenantScopeNotEstablishedException">
    /// The file is tenant-scoped and no scope has been established to compare it against.
    /// </exception>
    private async Task<(FileAccessStatus Status, StoredFile? File)> ResolveAsync(string fileName, bool tracked, CancellationToken cancellationToken)
    {
        var query = dbContext.StoredFiles
            .AcrossAllTenants()
            .Where(f => f.FileName == fileName);

        var storedFile = tracked
            ? await query.FirstOrDefaultAsync(cancellationToken)
            : await query
                .AsNoTracking()
                .Select(f => new StoredFile
                {
                    Id = f.Id,
                    TenantId = f.TenantId,
                    OwnerUserId = f.OwnerUserId,
                    FileName = f.FileName,
                    OriginalFileName = f.OriginalFileName
                })
                .FirstOrDefaultAsync(cancellationToken);

        if (storedFile is null)
        {
            return (FileAccessStatus.NotFound, null);
        }

        // An account-owned file names no tenant, so it is judged against the account alone and
        // never against the active scope - which is exactly what lets its owner read it while
        // acting in any tenant, or in none at all.
        if (storedFile.TenantId is null)
        {
            return storedFile.OwnerUserId is { } ownerUserId && ownerUserId == currentUserService.GetCurrentUserId()
                ? (FileAccessStatus.Granted, storedFile)
                : (FileAccessStatus.CrossTenantAccess, null);
        }

        // The owning tenant's own state is read before the caller's, so a suspended or deleted
        // tenant's files stop being served to anybody while their content is retained. A deleted
        // tenant is a soft-deleted row, which this query does not see, so it answers as missing.
        var owningTenant = await dbContext.Tenants
            .AsNoTracking()
            .Where(t => t.Id == storedFile.TenantId)
            .Select(t => new { t.Status })
            .FirstOrDefaultAsync(cancellationToken);

        if (owningTenant is null)
        {
            return (FileAccessStatus.TenantNotFound, null);
        }

        if (owningTenant.Status != TenantStatus.Active)
        {
            return (FileAccessStatus.TenantSuspended, null);
        }

        return storedFile.TenantId == tenantContext.CurrentTenantId
            ? (FileAccessStatus.Granted, storedFile)
            : (FileAccessStatus.CrossTenantAccess, null);
    }

    /// <summary>
    /// Reads the file's leading bytes and refuses it unless they carry the signature its extension
    /// promises, then answers a stream that still yields the whole file from its first byte.
    /// </summary>
    /// <param name="stream">The uploaded content, positioned at its start.</param>
    /// <param name="extension">The upload's normalized extension.</param>
    /// <param name="cancellationToken">Token used to cancel the asynchronous operation.</param>
    /// <returns>
    /// <paramref name="stream"/> rewound when it can seek; otherwise a copy of the whole content.
    /// </returns>
    /// <exception cref="FileTypeNotAllowedException">The leading bytes do not match.</exception>
    private static async Task<Stream> CheckSignatureAsync(Stream stream, string extension, CancellationToken cancellationToken)
    {
        var header = new byte[FileTypePolicy.SignatureLength];
        var read = await stream.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancellationToken);
        if (!FileTypePolicy.MatchesSignature(extension, header.AsSpan(0, read)))
        {
            throw new FileTypeNotAllowedException(extension);
        }

        if (stream.CanSeek)
        {
            stream.Seek(-read, SeekOrigin.Current);
            return stream;
        }

        // A stream that cannot seek cannot give back what was read, so the header and the rest are
        // joined in memory - the payload limit bounds how much that can be.
        var copy = new MemoryStream();
        await copy.WriteAsync(header.AsMemory(0, read), cancellationToken);
        await stream.CopyToAsync(copy, cancellationToken);
        copy.Position = 0;
        return copy;
    }

    /// <summary>
    /// Writes the attribution record, opening platform scope for an account-owned file.
    /// </summary>
    /// <param name="storedFile">The record to persist.</param>
    /// <param name="accountOwned">Whether the file belongs to an account rather than to a tenant.</param>
    /// <param name="cancellationToken">Token used to cancel the asynchronous operation.</param>
    /// <remarks>
    /// The scope is needed because save-time attribution stamps the active tenant onto a
    /// tenant-scoped row that names none: without it, a profile image uploaded while acting in a
    /// tenant would quietly become that tenant's data and vanish when its owner switched tenants.
    /// It covers the save rather than only the add, since the stamping happens at save time, so a
    /// caller must not be holding unsaved additions of other tenant-scoped rows in the same
    /// <see cref="AppDbContext"/> when it uploads an account-owned file: those rows would be
    /// flushed here in platform scope and stamped with no tenant. Save that work first.
    /// </remarks>
    private async Task PersistAsync(StoredFile storedFile, bool accountOwned, CancellationToken cancellationToken)
    {
        using IDisposable? platformScope = accountOwned ? tenantContext.BeginPlatformScope() : null;

        dbContext.StoredFiles.Add(storedFile);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Returns the tenant a tenant-scoped upload is attributed to. Platform scope is refused rather
    /// than read as "no tenant": a file that belongs to no tenant and to no account belongs to
    /// nobody, and nothing would ever be allowed to read it again.
    /// </summary>
    /// <returns>The identifier of the tenant currently being acted for.</returns>
    /// <exception cref="TenantScopeNotEstablishedException">No tenant scope has been established.</exception>
    /// <exception cref="InvalidOperationException">The active scope is platform scope rather than a tenant.</exception>
    private Guid RequireActiveTenantId()
        => tenantContext.CurrentTenantId
           ?? throw new InvalidOperationException(
               "A tenant-scoped file must be uploaded while acting in a tenant. Upload it as account-owned to attribute it to the calling account instead.");

    /// <summary>
    /// Returns the account an account-owned upload belongs to, refusing an unauthenticated caller:
    /// there would be no account for the file to belong to, and therefore no one able to read it.
    /// </summary>
    /// <returns>The identifier of the account making the request.</returns>
    /// <exception cref="UserIdNullException">The request carries no authenticated account.</exception>
    private Guid RequireCurrentUserId()
        => currentUserService.GetCurrentUserId() ?? throw new UserIdNullException();
}

/// <summary>
/// Result of a download attempt, bundling the verdict with the file's content stream and its
/// names. Content is present only when <see cref="Status"/> is
/// <see cref="FileAccessStatus.Granted"/>; every other status carries the reason and nothing else,
/// so a refused download has nothing to stream by construction.
/// </summary>
[AllowOutside]
public sealed class FileDownloadResult
{
    public FileAccessStatus Status { get; init; }
    public Stream Content { get; init; } = Stream.Null;
    /// <summary>
    /// The unique stored name, whose extension decides the type and disposition the file is served
    /// with (<see cref="FileServingPolicy.ApplyTo"/>). No content type is carried: the one recorded at
    /// upload came from the client and is never served.
    /// </summary>
    public string FileName { get; init; } = string.Empty;
    public string OriginalFileName { get; init; } = string.Empty;
}

/// <summary>
/// Result of a delete attempt. It carries only the verdict: the file was removed, or it was left
/// alone for the reason named.
/// </summary>
[AllowOutside]
public sealed class FileDeleteResult
{
    public FileAccessStatus Status { get; init; }
}