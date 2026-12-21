using Backend.Attributes;

namespace Backend.Features.FileManagement.Core;

/// <summary>
/// <see cref="IStorageProvider"/> implementation that stores files on the local
/// filesystem under an <c>uploads</c> folder inside the web host's content root.
/// </summary>
[NoDirectUse]
public class LocalStorageProvider(IWebHostEnvironment webHostEnvironment) : IStorageProvider
{
    private readonly string _storagePath = Path.GetFullPath(Path.Combine(webHostEnvironment.ContentRootPath, "uploads"));

    /// <summary>
    /// The full path of <paramref name="fileName"/> inside the uploads folder. A name must be a single
    /// file name: one holding either separator is refused on every OS, since Linux and macOS read
    /// <c>\</c> as part of a name where Windows reads it as a folder, and the same name must mean the
    /// same file wherever the API runs.
    /// </summary>
    /// <exception cref="ArgumentException">The name is empty, holds a separator, or resolves outside the uploads folder.</exception>
    private string GetSafePath(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)
            || fileName.IndexOfAny(['/', '\\']) >= 0
            || fileName != Path.GetFileName(fileName))
        {
            throw new ArgumentException("The file name is invalid.", nameof(fileName));
        }

        var path = Path.GetFullPath(Path.Combine(_storagePath, fileName));
        var storagePrefix = _storagePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                            + Path.DirectorySeparatorChar;
        if (!path.StartsWith(storagePrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The file name is invalid.", nameof(fileName));
        }

        return path;
    }

    /// <summary>
    /// Creates the uploads directory on disk if it does not already exist.
    /// </summary>
    private void EnsureDirectoryExists()
    {
        if (!Directory.Exists(_storagePath))
        {
            Directory.CreateDirectory(_storagePath);
        }
    }

    /// <summary>
    /// Writes the supplied stream to a file in the uploads directory, creating the
    /// directory if needed, and returns the stored filename.
    /// </summary>
    public async Task<string> SaveAsync(Stream stream, string fileName, string contentType)
    {
        EnsureDirectoryExists();
        var path = GetSafePath(fileName);
        await using var fileStream = new FileStream(path, FileMode.Create);
        await stream.CopyToAsync(fileStream);
        return fileName;
    }

    /// <summary>
    /// Opens a read-only file stream for the requested filename, or returns
    /// <c>null</c> when the file does not exist on disk.
    /// </summary>
    public Task<Stream?> GetAsync(string fileName)
    {
        var path = GetSafePath(fileName);
        if (!File.Exists(path))
        {
            return Task.FromResult<Stream?>(null);
        }

        return Task.FromResult<Stream?>(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read));
    }

    /// <summary>
    /// Removes the file from disk if it exists; no-op when the file is already absent.
    /// </summary>
    public Task DeleteAsync(string fileName)
    {
        var path = GetSafePath(fileName);
        if (File.Exists(path))
        {
            File.Delete(path);
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// Returns whether a file with the given name currently exists in the uploads
    /// directory.
    /// </summary>
    public bool Exists(string fileName)
    {
        var path = GetSafePath(fileName);
        return File.Exists(path);
    }
}
