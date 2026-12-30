using System.Diagnostics;
using EasyForNetTool.Generator;

namespace EasyForNetTool.Tests.Generator;

/// <summary>
/// Tests for how the coding agents' setup reaches a generated project: one copy of the skills, without
/// the ones that are about something else, each agent's settings, and documents that name the project.
/// </summary>
public class AgentLayerTests
{
    /// <summary>
    /// Tests that each template's setup, laid out as the generator lays it out, holds every agent's
    /// settings and no left-out skill, names the project rather than the template, and passes the
    /// project's own tests of it once <c>.claude/skills</c> is linked.
    /// </summary>
    [Theory]
    [InlineData("multi-tenant")]
    [InlineData("user-facing")]
    public async Task Generated_Agent_Layer_Suits_The_Project(string templateName)
    {
        Assert.SkipUnless(NodeIsAvailable(), "node is not on the PATH, so the project's own tests cannot run here.");
        var template = ProjectTemplate.Find(templateName);
        var root = Path.GetDirectoryName(CustomizeAppSettingsTests.FindTemplateFile("agentic.config.json"))!;
        var dir = CreateTempDir();
        try
        {
            CreateProjectGenerator.CopyAgentLayer(root, dir, template);
            // the link is this machine's, so it is never copied, as itself or as the files behind it
            Assert.False(Directory.Exists(Path.Combine(dir, ".claude", "skills")));

            CopyTree(Path.Combine(root, "scripts"), Path.Combine(dir, "scripts"));
            foreach (var file in new[] { "agentic.config.json", ".mcp.json", "package.json", "CODING_STANDARDS.md", "skills-lock.json", ".gitignore" })
                File.Copy(Path.Combine(root, file), Path.Combine(dir, file));
            foreach (var (resource, file) in new[] { (template.AgentsResource, "AGENTS.md"), (ProjectTemplate.ClaudeResource, "CLAUDE.md") })
            {
                await using var stream = typeof(CreateProjectGenerator).Assembly.GetManifestResourceStream($"EasyForNetTool.{resource}")!;
                await using var target = File.Create(Path.Combine(dir, file));
                await stream.CopyToAsync(target, TestContext.Current.CancellationToken);
            }
            CreateProjectGenerator.ApplyOverlay(Path.Combine(root, "src", template.Name), dir);
            await CreateProjectGenerator.WriteAppsAsync(Path.Combine(dir, "agentic.config.json"), template);
            await CreateProjectGenerator.RewriteAgentDocsAsync(dir, "Backend", "Demo");

            var skills = Directory.GetDirectories(Path.Combine(dir, ".agents", "skills")).Select(d => Path.GetFileName(d)!).ToList();
            Assert.Contains("implement", skills);
            Assert.Contains("backend-endpoint", skills);
            Assert.Empty(skills.Intersect(CreateProjectGenerator.AgentLayerExclusions(template)));
            foreach (var file in new[]
                     {
                         ".claude/settings.json", ".codex/config.toml", ".codex/hooks.json", ".opencode/plugins/guard.js", "opencode.json",
                         "docs/agents/issue-tracker.md", "docs/architecture/backend.md", "docs/architecture/frontend.md", "docs/development.md",
                     })
                Assert.True(File.Exists(Path.Combine(dir, file)), $"{file} is missing.");
            Assert.False(Directory.Exists(Path.Combine(dir, "docs", "lessons")));

            var docs = Directory.EnumerateFiles(Path.Combine(dir, "docs"), "*.md", SearchOption.AllDirectories)
                .Concat(Directory.EnumerateFiles(Path.Combine(dir, ".agents"), "*.md", SearchOption.AllDirectories))
                .Append(Path.Combine(dir, "AGENTS.md"))
                .Append(Path.Combine(dir, "CODING_STANDARDS.md"))
                .ToDictionary(f => Path.GetRelativePath(dir, f), File.ReadAllText);
            Assert.Empty(docs.Where(d => d.Value.Contains("EasyForNet") || d.Value.Contains("Backend.csproj") || d.Value.Contains("src/multi-tenant") || d.Value.Contains("src/user-facing")).Select(d => d.Key));
            Assert.Contains(docs, d => d.Value.Contains("Demo.csproj"));
            Assert.Contains("Demo.slnx", docs["AGENTS.md"]);

            // the project's CI runs these against this setup
            foreach (var arguments in new[] { new[] { "scripts/link-skills.mjs" }, ["scripts/test.mjs", "agent-setup"], ["scripts/test.mjs", "guard"], ["scripts/test.mjs", "conventions"] })
            {
                var (exitCode, output) = await RunAsync("node", arguments, dir);
                Assert.True(exitCode == 0, output);
            }
            Assert.True(File.Exists(Path.Combine(dir, ".claude", "skills", "implement", "SKILL.md")));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static bool NodeIsAvailable()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("node", "--version") { RedirectStandardOutput = true, RedirectStandardError = true });
            return process?.WaitForExit(10_000) == true && process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(string command, string[] arguments, string workingDirectory)
    {
        var info = new ProcessStartInfo(command) { WorkingDirectory = workingDirectory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (process.ExitCode, await stdout + await stderr);
    }

    private static void CopyTree(string source, string target)
    {
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            if (relative.Split(Path.DirectorySeparatorChar).Contains("node_modules"))
                continue;
            var destination = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "efn-agents-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
