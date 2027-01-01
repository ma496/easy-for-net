using EasyForNetTool.Generator;

namespace EasyForNetTool.Tests.Generator;

/// <summary>
/// Tests for what <see cref="ProjectLayout"/> leaves behind when the template repository holds things its history
/// does not show. They are apart from <see cref="ProjectLayoutTests"/>, whose repository has neither.
/// </summary>
public sealed class LocalFilesLayoutTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "efn-layout-" + Guid.NewGuid().ToString("N"));

    /// <summary>Deletes the repository and the project of a test.</summary>
    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, true);
    }

    /// <summary>
    /// Tests that the link from <c>.claude/skills</c> to the skills, which each machine makes, is laid out neither as
    /// itself nor as the files behind it, and that a <c>.gitkeep</c> stays behind.
    /// </summary>
    [Fact]
    public async Task Should_Not_Copy_The_Skill_Link_Or_A_Gitkeep()
    {
        var repository = Path.Combine(_directory, "repository");
        await WorkingTree.CopySmallTemplateRepositoryAsync(repository);
        var link = Path.Combine(repository, ".claude", "skills");
        try
        {
            Directory.CreateSymbolicLink(link, Path.Combine(repository, ".agents", "skills"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip($"links cannot be created here: {ex.Message}");
        }
        Assert.True(File.Exists(Path.Combine(link, "implement", "SKILL.md")));
        await File.WriteAllTextAsync(Path.Combine(repository, "docker", ".gitkeep"), "", TestContext.Current.CancellationToken);
        var target = Path.Combine(_directory, "demo-app");

        await ProjectLayout.CreateAsync(repository, target, new() { Name = "demo-app" }, DevPorts.Default);

        Assert.True(File.Exists(Path.Combine(target, ".claude", "settings.json")));
        Assert.False(Path.Exists(Path.Combine(target, ".claude", "skills")));
        Assert.Empty(Directory.EnumerateFiles(target, ".gitkeep", SearchOption.AllDirectories));
    }
}
