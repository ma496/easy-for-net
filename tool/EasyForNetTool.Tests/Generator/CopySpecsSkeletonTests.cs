using EasyForNetTool.Generator;

namespace EasyForNetTool.Tests.Generator;

/// <summary>
/// Unit tests for <see cref="CreateProjectGenerator.CopySpecsSkeleton"/>, run against the template's own
/// specs folder, so a new project starts with the spec guides - and none of the template
/// repository's own work.
/// </summary>
public class CopySpecsSkeletonTests
{
    /// <summary>
    /// Tests that the skeleton holds exactly the guides - no spec, task, lesson, build record or .gitkeep.
    /// </summary>
    [Fact]
    public void Should_Lay_Out_Only_The_Shared_Skeleton()
    {
        // Arrange
        var templateDir = Path.GetDirectoryName(Path.GetDirectoryName(CustomizeAppSettingsTests.FindTemplateFile("specs", "TEMPLATE.md")))!;
        var target = Path.Combine(Path.GetTempPath(), "efn-skeleton-" + Guid.NewGuid().ToString("N"));
        try
        {
            // Act
            CreateProjectGenerator.CopySpecsSkeleton(templateDir, target);

            // Assert
            var files = Directory.GetFiles(target, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(target, f).Replace('\\', '/'))
                .Order()
                .ToArray();
            Assert.Equal(
                [
                    "specs/README.md",
                    "specs/TEMPLATE.md",
                ],
                files);
            Assert.False(Directory.Exists(Path.Combine(target, "docs")));
            Assert.False(Directory.Exists(Path.Combine(target, ".tasks")));
        }
        finally
        {
            if (Directory.Exists(target))
                Directory.Delete(target, recursive: true);
        }
    }
}
