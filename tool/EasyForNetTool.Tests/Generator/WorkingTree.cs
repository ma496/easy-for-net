using System.Diagnostics;

namespace EasyForNetTool.Tests.Generator;

/// <summary>
/// Copies a checkout as it stands on disk, uncommitted edits included, without the files Git ignores: those
/// hold secrets and build output.
/// </summary>
static class WorkingTree
{
    /// <summary>The root of the template repository these tests are built in.</summary>
    internal static string TemplateRepository => Path.GetDirectoryName(CustomizeAppSettingsTests.FindTemplateFile("agentic.config.json"))!;

    /// <summary>
    /// Copies the tracked files and the new ones Git does not ignore. A tracked file deleted from disk is skipped.
    /// </summary>
    /// <param name="repository">The checkout's root.</param>
    /// <param name="target">The folder to copy into; created when it is missing.</param>
    internal static async Task CopyAsync(string repository, string target)
    {
        foreach (var path in await ListAsync(repository))
        {
            var source = Path.Combine(repository, path);
            if (!File.Exists(source))
                continue;
            var destination = Path.Combine(target, path);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            // a path in the middle of a merge conflict is listed once for each side
            File.Copy(source, destination, overwrite: true);
        }
    }

    /// <summary>
    /// Copies the template repository to a folder a test may change, without the C# files layout does not ask for by
    /// name: rewriting them is most of a layout's time.
    /// </summary>
    /// <param name="target">The folder to copy into; created when it is missing.</param>
    internal static async Task CopySmallTemplateRepositoryAsync(string target)
    {
        await CopyAsync(TemplateRepository, target);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(target, "src"), "*.cs", SearchOption.AllDirectories).ToList())
            if (Path.GetFileName(file) is not ("Meta.cs" or "Program.cs" or "FeatureDependencyTests.cs"))
                File.Delete(file);
    }

    private static async Task<string[]> ListAsync(string repository)
    {
        // -z: paths as they are, where Git otherwise quotes the ones with special characters
        using var process = Process.Start(new ProcessStartInfo("git", ["ls-files", "-z", "--cached", "--others", "--exclude-standard"])
        {
            WorkingDirectory = repository,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"git ls-files failed in '{repository}': {await error}");
        return (await output).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }
}
