using EasyForNetTool.Generator;

namespace EasyForNetTool.Tests.Generator;

/// <summary>
/// Unit tests for <see cref="CreateProjectGenerator.TemplateCacheDirectory"/>.
/// </summary>
public class TemplateCacheDirectoryTests
{
    /// <summary>
    /// Tests that the cache lands in the user's data folder even when that folder does not exist yet, as on a
    /// fresh Linux account, and not in the folder the tool runs in.
    /// </summary>
    [Fact]
    public void Should_Use_The_Data_Folder_When_It_Does_Not_Exist_Yet()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "only Linux takes the data folder from XDG_DATA_HOME, which this test points elsewhere.");

        // Arrange
        var root = Path.Combine(Path.GetTempPath(), "efn-cache-" + Guid.NewGuid().ToString("N"));
        var dataFolder = Path.Combine(root, "share");
        var previous = Environment.GetEnvironmentVariable("XDG_DATA_HOME");

        try
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", dataFolder);

            // Act
            var directory = CreateProjectGenerator.TemplateCacheDirectory();

            // Assert
            Assert.Equal(Path.Combine(dataFolder, "EasyForNet", "Templates"), directory);
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", previous);
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    /// <summary>
    /// Tests that the cache folder is a full path on every system, never one relative to the current folder.
    /// </summary>
    [Fact]
    public void Should_Be_A_Full_Path()
    {
        Assert.True(Path.IsPathFullyQualified(CreateProjectGenerator.TemplateCacheDirectory()));
    }
}
