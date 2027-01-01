namespace EasyForNetTool.Generator;

/// <summary>
/// Keeps a complete template repository on disk for each version asked for.
/// </summary>
/// <param name="directory">The folder holding one subfolder per version; created when it is missing.</param>
/// <param name="move">Renames a folder, <see cref="Directory.Move"/> unless a test needs it to fail.</param>
sealed class TemplateCache(string directory, Action<string, string>? move = null)
{
    /// <summary>How often a fetched version is renamed before the run gives up, and the wait between two tries.</summary>
    private const int MoveAttempts = 5;

    private static readonly TimeSpan _moveRetryDelay = TimeSpan.FromMilliseconds(250);

    private readonly Action<string, string> _move = move ?? Directory.Move;

    /// <summary>
    /// The folder the template repository is cached in, one subfolder per tool version. The user's data folder
    /// is created when it is missing (a fresh Linux account or a container): without that option .NET answers
    /// an empty path for it, which would put the cache in whatever folder the tool runs in.
    /// </summary>
    internal static string DefaultDirectory() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
        "EasyForNet",
        "Templates");

    /// <summary>
    /// Returns the folder of a complete template repository, checked out at the tag <c>v{version}</c>. A
    /// version already in the cache is used as it is, with neither Git nor the network.
    /// </summary>
    /// <remarks>
    /// A version is fetched into a temporary folder beside it and then renamed, so a folder with a version's
    /// name is always complete. One seeded by cloning straight into it is trusted the same way.
    /// </remarks>
    /// <param name="version">The version, which also names its folder.</param>
    /// <param name="repositoryUrl">The address the template repository is cloned from when the version is not cached.</param>
    /// <exception cref="Exception">The clone or the checkout failed; the cache holds no folder for the version.</exception>
    internal async Task<string> GetAsync(string version, string repositoryUrl)
    {
        var versionDirectory = Path.Combine(directory, version);
        if (Directory.Exists(versionDirectory))
            return versionDirectory;

        Directory.CreateDirectory(directory);
        // a name of its own for every run; short, because Windows limits the length of the paths inside it
        var temporaryDirectory = Path.Combine(directory, $"tmp-{Guid.NewGuid().ToString("N")[..8]}");
        try
        {
            await FetchAsync(version, repositoryUrl, temporaryDirectory);
            await MoveAsync(temporaryDirectory, versionDirectory);
        }
        finally
        {
            // gone already when it became the version's folder; one that cannot be deleted is harmless, since it never has a version's name
            Helpers.TryDeleteDirectory(temporaryDirectory);
        }

        return versionDirectory;
    }

    /// <summary>
    /// Gives a fetched version its name, unless another run has finished the same version first: then that run's
    /// folder is the one to use. Anything else that stops it is tried again, since a virus scanner on Windows
    /// holds new files for a moment.
    /// </summary>
    private async Task MoveAsync(string temporaryDirectory, string versionDirectory)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                _move(temporaryDirectory, versionDirectory);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (Directory.Exists(versionDirectory))
                    return;
                if (attempt == MoveAttempts)
                    throw;
            }
            await Task.Delay(_moveRetryDelay);
        }
    }

    /// <summary>
    /// Clones the repository into <paramref name="targetDirectory"/> and checks out the version's tag.
    /// </summary>
    private static async Task FetchAsync(string version, string repositoryUrl, string targetDirectory)
    {
        Console.WriteLine("Cloning template repository...");
        try
        {
            await ExternalCommand.RunAsync("git", $"clone \"{repositoryUrl}\" \"{targetDirectory}\"");
        }
        catch (Exception ex)
        {
            throw new Exception($"Failed to clone template repository. Please ensure Git is installed and accessible. Error: {ex.Message}", ex);
        }

        Console.WriteLine($"Checking out version {version}...");
        try
        {
            await ExternalCommand.RunAsync("git", $"-C \"{targetDirectory}\" checkout tags/v{version}");
        }
        catch (Exception ex)
        {
            throw new Exception($"Failed to checkout version {version}. The version might not exist. Error: {ex.Message}", ex);
        }
    }
}
