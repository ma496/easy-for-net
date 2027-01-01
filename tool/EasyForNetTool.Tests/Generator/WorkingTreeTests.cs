namespace EasyForNetTool.Tests.Generator;

/// <summary>
/// Tests for <see cref="WorkingTree"/>, which decides what the layout tests read from a developer's checkout.
/// </summary>
public class WorkingTreeTests
{
    /// <summary>
    /// Tests that uncommitted edits and new files are copied, and that an ignored file and one deleted from disk are not.
    /// </summary>
    [Fact]
    public async Task Should_Copy_What_Git_Lists_As_It_Is_On_Disk()
    {
        var dir = Path.Combine(Path.GetTempPath(), "efn-tree-" + Guid.NewGuid().ToString("N"));
        var repository = Path.Combine(dir, "repository");
        var copy = Path.Combine(dir, "copy");
        try
        {
            await ExternalCommand.RunAsync("git", $"init \"{repository}\"");
            Write(".gitignore", "secret.txt\n");
            Write("edited.txt", "staged");
            Write("deleted.txt", "staged");
            await ExternalCommand.RunAsync("git", $"-C \"{repository}\" add .");
            Write("edited.txt", "edited");
            Write("folder/new.txt", "new");
            Write("folder/secret.txt", "secret");
            File.Delete(Path.Combine(repository, "deleted.txt"));

            await WorkingTree.CopyAsync(repository, copy);

            var files = Directory.EnumerateFiles(copy, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(copy, f).Replace('\\', '/'))
                .Order(StringComparer.Ordinal);
            Assert.Equal([".gitignore", "edited.txt", "folder/new.txt"], files);
            Assert.Equal("edited", await File.ReadAllTextAsync(Path.Combine(copy, "edited.txt"), TestContext.Current.CancellationToken));
        }
        finally
        {
            // Git marks its object files read-only, which Windows refuses to delete
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(dir, true);
        }

        void Write(string path, string text)
        {
            var file = Path.Combine(repository, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
        }
    }
}
