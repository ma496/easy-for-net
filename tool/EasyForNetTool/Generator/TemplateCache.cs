namespace EasyForNetTool.Generator;

/// <summary>
/// Keeps a complete template repository on disk for each version asked for.
/// </summary>
/// <param name="directory">The folder holding one subfolder per version; created when it is missing.</param>
sealed class TemplateCache(string directory)
{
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
            Directory.Move(temporaryDirectory, versionDirectory);
        }
        catch (IOException) when (Directory.Exists(versionDirectory))
        {
            // another run finished the same version first, so its folder is the one to use
            TryDelete(temporaryDirectory);
        }
        catch
        {
            TryDelete(temporaryDirectory);
            throw;
        }

        return versionDirectory;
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

    /// <summary>
    /// Deletes a temporary folder if it can. One that stays is harmless: it never has a version's name.
    /// </summary>
    private static void TryDelete(string temporaryDirectory)
    {
        try
        {
            if (Directory.Exists(temporaryDirectory))
                Directory.Delete(temporaryDirectory, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // what stopped the fetch is the error to report
        }
    }
}
