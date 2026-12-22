using System.Text.RegularExpressions;
using EasyForNetTool.Generator;

namespace EasyForNetTool.Tests.Generator;

/// <summary>
/// Unit tests for the <c>.github/dependabot.yml</c> a project is given
/// (<see cref="ProjectTemplate.DependabotResource"/>), against the files each template ships.
/// </summary>
public class DependabotTests
{
    /// <summary>
    /// Tests that the file names, for each ecosystem, exactly the directories of the generated layout
    /// that hold something to update - so no template, overlay or tool path, and nothing missing.
    /// </summary>
    [Theory]
    [InlineData("multi-tenant")]
    [InlineData("user-facing")]
    public void Names_Exactly_The_Directories_The_Generated_Layout_Has(string templateName)
    {
        var root = Path.GetDirectoryName(CustomizeAppSettingsTests.FindTemplateFile("agentic.config.json"))!;
        var template = Path.Combine(root, "src", templateName);
        // where the generator puts each folder, with every folder below the copied ones
        (string Source, string Target)[] folders =
        [
            (root, "/"),
            .. Tree(Path.Combine(root, "docker"), "/docker"),
            .. Tree(Path.Combine(template, "backend"), "/src/backend"),
            .. Tree(Path.Combine(template, "frontend", "web"), "/src/frontend/web"),
        ];
        string[] Holding(string pattern) => folders
            .Where(f => Directory.EnumerateFiles(f.Source, pattern).Any())
            .Select(f => f.Target)
            .Order(StringComparer.Ordinal)
            .ToArray();

        var named = Read();

        Assert.Equal(["docker", "docker-compose", "github-actions", "npm", "nuget"], named.Keys.Order());
        Assert.Equal(Holding("pnpm-lock.yaml"), named["npm"]);
        Assert.Equal(Holding("*.csproj"), named["nuget"]);
        Assert.Equal(Holding("*Dockerfile"), named["docker"]);
        Assert.Equal(Holding("docker-compose*.yml"), named["docker-compose"]);
        Assert.Equal(["/"], named["github-actions"]);
    }

    /// <summary>A folder and every folder below it that holds source, with its generated path.</summary>
    private static IEnumerable<(string Source, string Target)> Tree(string source, string target)
    {
        string[] generated = ["bin", "obj", "node_modules", ".next"];
        return Directory.EnumerateDirectories(source)
            .Where(d => !generated.Contains(Path.GetFileName(d)))
            .SelectMany(d => Tree(d, $"{target}/{Path.GetFileName(d)}"))
            .Prepend((source, target));
    }

    /// <summary>The directories of each ecosystem in the embedded file.</summary>
    private static Dictionary<string, string[]> Read()
    {
        using var stream = typeof(CreateProjectGenerator).Assembly.GetManifestResourceStream($"EasyForNetTool.{ProjectTemplate.DependabotResource}")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd()
            .Split("- package-ecosystem: ")
            .Skip(1)
            .ToDictionary(
                entry => entry[..entry.IndexOfAny(['\r', '\n'])],
                entry => Regex.Matches(entry, @"^ {6}- (/\S*)\s*$", RegexOptions.Multiline).Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal).ToArray());
    }
}
