using System.Text.RegularExpressions;
using EasyForNetTool.Generator;

namespace EasyForNetTool.Tests.Generator;

/// <summary>
/// Tests that no file of a generated app still shows the template's display name.
/// </summary>
public class ReplaceDisplayNameTests
{
    /// <summary>
    /// Copies every template file that carries the name, renames the copy, and expects none of it left:
    /// a name in a kind of file the generator does not rewrite would reach every new project's visitors.
    /// </summary>
    [Theory]
    [InlineData("multi-tenant")]
    [InlineData("user-facing")]
    public async Task Should_Leave_No_Template_Name(string template)
    {
        // Arrange
        var templatePath = Path.Combine(Path.GetDirectoryName(CustomizeAppSettingsTests.FindTemplateFile("agentic.config.json"))!, "src", template);
        var dir = Path.Combine(Path.GetTempPath(), "efn-display-name-" + Guid.NewGuid().ToString("N"));
        var source = Path.Combine(dir, "src");
        try
        {
            Directory.CreateDirectory(Path.Combine(source, "frontend", "web"));
            Directory.CreateDirectory(Path.Combine(source, "backend", "Source", "Features", "Localization", "Core", "Resources"));
            foreach (var file in Directory.EnumerateFiles(Path.Combine(templatePath, "overlay", "docs"), "*.md", SearchOption.AllDirectories))
            {
                var target = Path.Combine(dir, Path.GetRelativePath(Path.Combine(templatePath, "overlay"), file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
            var copied = 0;
            foreach (var root in new[] { "backend", Path.Combine("frontend", "web") })
            {
                foreach (var file in SourceFiles(Path.Combine(templatePath, root)))
                {
                    var text = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
                    if (!TemplateName.IsMatch(text))
                        continue;
                    var target = Path.Combine(source, Path.GetRelativePath(templatePath, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await File.WriteAllTextAsync(target, text, TestContext.Current.CancellationToken);
                    copied++;
                }
            }
            Assert.NotEqual(0, copied);

            // Act
            await CreateProjectGenerator.ReplaceDisplayNameAsync(dir, "Demo App");

            // Assert
            var left = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                .Where(file => TemplateName.IsMatch(File.ReadAllText(file)))
                .Select(file => Path.GetRelativePath(dir, file));
            Assert.Empty(left);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static readonly Regex TemplateName = new(@"Easy\s+For\s+Net");

    private static readonly string[] Extensions = [".cs", ".json", ".ts", ".tsx", ".js", ".mjs", ".css", ".html", ".md", ".svg", ".txt", ".webmanifest"];

    private static readonly string[] Generated = ["bin", "obj", "node_modules", ".next", "Migrations"];

    /// <summary>The text files under a directory, leaving out what is built, installed or not copied.</summary>
    private static IEnumerable<string> SourceFiles(string directory)
        => Directory.EnumerateFiles(directory).Where(file => Extensions.Contains(Path.GetExtension(file)) && !Path.GetFileName(file).StartsWith("appsettings."))
            .Concat(Directory.EnumerateDirectories(directory)
                .Where(child => !Generated.Contains(Path.GetFileName(child)))
                .SelectMany(SourceFiles));
}
