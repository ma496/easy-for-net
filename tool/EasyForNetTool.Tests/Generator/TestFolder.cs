namespace EasyForNetTool.Tests.Generator;

/// <summary>
/// The folders tests make on disk.
/// </summary>
static class TestFolder
{
    /// <summary>
    /// Deletes a folder that may hold a Git repository, if it exists. Git marks its object files read-only, which
    /// Windows refuses to delete.
    /// </summary>
    internal static void Delete(string path)
    {
        if (!Directory.Exists(path))
            return;
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(path, true);
    }
}
