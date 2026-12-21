using Backend.Features.FileManagement.Core.Entities;
using Backend.Features.Identity.Core;
using Backend.Features.Settings.Core;

namespace Backend.Features.FileManagement.Core;

/// <summary>
/// Application-level service for uploading, downloading, and deleting files. Acts as a
/// thin coordinator over an <see cref="IStorageProvider"/>, adding unique filename generation and
/// ownership: every upload is recorded as a <see cref="StoredFile"/>, naming the owning account when
/// the file is account-owned, and every later read or delete is judged against that record rather
/// than against the name the caller supplied.
/// </summary>
[AllowOutside]
public interface IFileService
{
    /// <summary>
    /// Persists the supplied stream and returns the record under which it was saved.
    /// </summary>
    /// <param name="stream">The content to upload.</param>
    /// <param name="fileName">
    /// The original filename, whose extension decides the file's type: whether it may be uploaded at
    /// all, the signature its content must carry, and the content type recorded for it - which is the
    /// server's, never one a client claims.
    /// </param>
    /// <param name="accountOwned">
    /// <see langword="true"/> for a file that belongs to the caller's account - a profile image and
    /// the like - which only its owner reads back. <see langword="false"/>, the default, stores an
    /// application file any signed-in caller may read.
    /// </param>
    /// <param name="cancellationToken">Token used to cancel the asynchronous operation.</param>
    /// <returns>The identifier and unique filename assigned to the stored file.</returns>
    /// <remarks>
    /// Ownership and the file's type are settled before a single byte is written, so a refused upload
    /// stores nothing. The type is held to the resolved <see cref="FileManagementSettings"/>.
    /// </remarks>
    /// <exception cref="FileTypeNotAllowedException">
    /// The file has no extension, its extension is denied or not allowed, or its leading bytes do not
    /// carry the signature its extension promises.
    /// </exception>
    /// <exception cref="UserIdNullException">
    /// The upload is account-owned and there is no authenticated account to own it.
    /// </exception>
    Task<UploadedFile> UploadAsync(Stream stream, string fileName, bool accountOwned = false, CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves the stored file against the caller and, when that grants access, returns its content
    /// stream and content type.
    /// </summary>
    /// <param name="fileName">The unique filename returned from a prior upload.</param>
    /// <param name="cancellationToken">Token used to cancel the asynchronous operation.</param>
    /// <returns>
    /// A result carrying <see cref="FileAccessStatus.Granted"/> together with the content, or the
    /// status that describes the refusal and no content.
    /// </returns>
    Task<FileDownloadResult> DownloadAsync(string fileName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens a stored file by its identifier with no access check at all. Only for content the caller
    /// has already decided is public - an image a published page references, say - because whoever
    /// can reach the caller reads the file.
    /// </summary>
    /// <param name="fileId">The <see cref="StoredFile"/> identifier.</param>
    /// <param name="cancellationToken">Token used to cancel the asynchronous operation.</param>
    /// <returns>The content, or <see cref="FileAccessStatus.NotFound"/> when no such file is stored.</returns>
    Task<FileDownloadResult> OpenPublicAsync(Guid fileId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves the stored file against the caller exactly as a download does and, when that grants
    /// access, removes both the record and the content from storage.
    /// </summary>
    /// <param name="fileName">The unique filename of the file to delete.</param>
    /// <param name="cancellationToken">Token used to cancel the asynchronous operation.</param>
    /// <returns>The status describing whether the file was deleted, and if not, why not.</returns>
    Task<FileDeleteResult> DeleteAsync(string fileName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether a stored file is account-owned by the given account. This is the test for a file
    /// another feature keeps as the account's own - a profile image above all - because an
    /// application file or another account's is never the caller's to adopt, nor to delete when it
    /// is replaced.
    /// </summary>
    /// <param name="fileName">The stored file name.</param>
    /// <param name="userId">The account the file must belong to.</param>
    /// <param name="cancellationToken">Token used to cancel the asynchronous operation.</param>
    /// <returns>
    /// <see langword="true"/> only for a file owned by <paramref name="userId"/>; an unknown name, an
    /// application file and another account's file all answer <see langword="false"/>.
    /// </returns>
    Task<bool> IsOwnedByAccountAsync(string fileName, Guid userId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Default <see cref="IFileService"/> implementation. It delegates the bytes to an
/// <see cref="IStorageProvider"/> and keeps the ownership question here.
/// </summary>
[NoDirectUse]
public class FileService(
    IStorageProvider storageProvider,
    AppDbContext dbContext,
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
    /// Checks the file's type, generates a unique filename from the record's identifier plus the
    /// original extension in lowercase, records the file with the server's content type for it, and
    /// delegates persistence of the content to the storage provider.
    /// </summary>
    public async Task<UploadedFile> UploadAsync(Stream stream, string fileName, bool accountOwned = false, CancellationToken cancellationToken = default)
    {
        // Ownership is settled before anything is written: an upload that may not be owned fails
        // here, with no orphaned bytes left in storage.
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

        var id = Guid.NewGuid();
        var storedName = $"{id}.{extension}";
        var storedFile = new StoredFile
        {
            Id = id,
            OwnerUserId = ownerUserId,
            FileName = storedName,
            OriginalFileName = fileName,
            ContentType = FileServingPolicy.ContentTypeOf(storedName)
        };

        await storageProvider.SaveAsync(content, storedFile.FileName, storedFile.ContentType);

        try
        {
            dbContext.StoredFiles.Add(storedFile);
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            // Left tracked as added, the record that just failed to save would be retried by the next
            // save on this context.
            dbContext.Entry(storedFile).State = EntityState.Detached;

            // Content stored without a record is unreachable forever. Remove it best-effort, then let
            // the original failure surface.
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

        return new UploadedFile(storedFile.Id, storedFile.FileName);
    }

    /// <summary>
    /// Resolves the file and, when access is granted, retrieves its content stream and the content
    /// type recorded at upload time.
    /// </summary>
    public async Task<FileDownloadResult> DownloadAsync(string fileName, CancellationToken cancellationToken = default)
    {
        var (status, storedFile) = await ResolveAsync(fileName, tracked: false, cancellationToken);
        if (storedFile is null)
        {
            return new FileDownloadResult { Status = status };
        }

        return await OpenAsync(storedFile);
    }

    /// <inheritdoc />
    public async Task<FileDownloadResult> OpenPublicAsync(Guid fileId, CancellationToken cancellationToken = default)
    {
        var storedFile = await dbContext.StoredFiles
            .AsNoTracking()
            .Where(f => f.Id == fileId)
            .Select(f => new StoredFile
            {
                Id = f.Id,
                OwnerUserId = f.OwnerUserId,
                FileName = f.FileName,
                OriginalFileName = f.OriginalFileName
            })
            .FirstOrDefaultAsync(cancellationToken);

        return storedFile is null
            ? new FileDownloadResult { Status = FileAccessStatus.NotFound }
            : await OpenAsync(storedFile);
    }

    /// <summary>
    /// Resolves the file and, when access is granted, removes the record and then the content.
    /// </summary>
    public async Task<FileDeleteResult> DeleteAsync(string fileName, CancellationToken cancellationToken = default)
    {
        var (status, storedFile) = await ResolveAsync(fileName, tracked: true, cancellationToken);
        if (storedFile is null)
        {
            return new FileDeleteResult { Status = status };
        }

        // The record goes first. While it exists the file is reachable, so a failure between the two
        // steps leaves a readable file rather than a record pointing at nothing.
        dbContext.StoredFiles.Remove(storedFile);
        await dbContext.SaveChangesAsync(cancellationToken);

        await storageProvider.DeleteAsync(storedFile.FileName);

        return new FileDeleteResult { Status = FileAccessStatus.Granted };
    }

    /// <summary>
    /// Answers whether the record names the given account as its owner.
    /// </summary>
    public async Task<bool> IsOwnedByAccountAsync(string fileName, Guid userId, CancellationToken cancellationToken = default)
        => await dbContext.StoredFiles
            .AnyAsync(f => f.FileName == fileName && f.OwnerUserId == userId, cancellationToken);

    private async Task<FileDownloadResult> OpenAsync(StoredFile storedFile)
    {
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
    /// Finds the record for a stored file name and decides whether this caller may have it: an
    /// application file is anybody's who is signed in, an account-owned one its owner's alone.
    /// </summary>
    private async Task<(FileAccessStatus Status, StoredFile? File)> ResolveAsync(string fileName, bool tracked, CancellationToken cancellationToken)
    {
        var query = dbContext.StoredFiles.Where(f => f.FileName == fileName);

        var storedFile = tracked
            ? await query.FirstOrDefaultAsync(cancellationToken)
            : await query
                .AsNoTracking()
                .Select(f => new StoredFile
                {
                    Id = f.Id,
                    OwnerUserId = f.OwnerUserId,
                    FileName = f.FileName,
                    OriginalFileName = f.OriginalFileName
                })
                .FirstOrDefaultAsync(cancellationToken);

        if (storedFile is null)
        {
            return (FileAccessStatus.NotFound, null);
        }

        if (storedFile.OwnerUserId is { } ownerUserId && ownerUserId != currentUserService.GetCurrentUserId())
        {
            return (FileAccessStatus.AccessDenied, null);
        }

        return (FileAccessStatus.Granted, storedFile);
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
    /// Returns the account an account-owned upload belongs to, refusing an unauthenticated caller.
    /// </summary>
    /// <exception cref="UserIdNullException">The request carries no authenticated account.</exception>
    private Guid RequireCurrentUserId()
        => currentUserService.GetCurrentUserId() ?? throw new UserIdNullException();
}

/// <summary>
/// The identity of a file that has just been stored: its record's identifier and the unique name the
/// file-management endpoints address it by.
/// </summary>
/// <param name="Id">The <see cref="StoredFile"/> identifier.</param>
/// <param name="FileName">The unique stored file name.</param>
[AllowOutside]
public sealed record UploadedFile(Guid Id, string FileName);

/// <summary>
/// Result of a download attempt, bundling the verdict with the file's content stream and its
/// names. Content is present only when <see cref="Status"/> is <see cref="FileAccessStatus.Granted"/>.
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
