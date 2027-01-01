using EasyForNetTool.Generator;

namespace EasyForNetTool.Tests.Generator;

/// <summary>
/// Tests for the template repository's own workflow that generates projects and builds them.
/// </summary>
public class TemplateWorkflowTests
{
    /// <summary>
    /// Tests that the workflow generates a project from every template the tool offers.
    /// </summary>
    [Fact]
    public void Should_Generate_Every_Template()
    {
        var matrix = Assert.Single(
            File.ReadAllLines(CustomizeAppSettingsTests.FindTemplateFile(".github", "workflows", "template.yml")),
            line => line.TrimStart().StartsWith("template: [", StringComparison.Ordinal));
        var generated = matrix[(matrix.IndexOf('[') + 1)..matrix.IndexOf(']')].Split(", ");

        Assert.Equal(ProjectTemplate.All.Select(template => template.Name).Order(), generated.Order());
    }
}
