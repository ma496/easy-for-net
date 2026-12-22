using EasyForNetTool.Generator;

namespace EasyForNetTool.Tests.Generator;

/// <summary>
/// Unit tests for <see cref="CreateProjectGenerator.CopyWorkflows"/>, run against the template
/// repository's own workflows, which a generated project gets as they are.
/// </summary>
public class CopyWorkflowsTests
{
    /// <summary>
    /// Tests that a project gets every workflow unchanged, that none names a path only the template
    /// repository has, and that nothing else under <c>.github</c> is copied.
    /// </summary>
    [Fact]
    public void Should_Copy_Only_The_Workflows_And_They_Name_No_Template_Path()
    {
        var templateDir = Path.GetDirectoryName(CustomizeAppSettingsTests.FindTemplateFile("agentic.config.json"))!;
        var target = Path.Combine(Path.GetTempPath(), "efn-workflows-" + Guid.NewGuid().ToString("N"));
        try
        {
            CreateProjectGenerator.CopyWorkflows(templateDir, target);

            var files = Directory.GetFiles(target, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(target, f).Replace('\\', '/'))
                .Order()
                .ToArray();
            Assert.Equal([".github/workflows/audit.yml", ".github/workflows/ci.yml"], files);
            foreach (var file in files)
            {
                var text = File.ReadAllText(Path.Combine(target, file));
                Assert.Equal(File.ReadAllText(Path.Combine(templateDir, file)), text);
                Assert.DoesNotContain("EasyForNet", text);
                Assert.DoesNotContain("tool/", text);
                Assert.All(ProjectTemplate.All, template => Assert.DoesNotContain(template.Name, text));
            }
        }
        finally
        {
            if (Directory.Exists(target))
                Directory.Delete(target, recursive: true);
        }
    }
}
