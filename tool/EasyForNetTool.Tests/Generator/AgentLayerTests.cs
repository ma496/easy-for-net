using System.Diagnostics;
using System.Text.Json.Nodes;
using EasyForNetTool.Generator;

namespace EasyForNetTool.Tests.Generator;

/// <summary>
/// Tests for how the agentic layer reaches a generated project: <c>.claude</c> and its Codex and
/// OpenCode copies are copied with the same exclusions, the sync manifest forgets what was left out,
/// and the namespace rewrite reaches the copies as it reaches their sources - so the project's own
/// <c>pnpm agents:sync --check</c> passes as generated.
/// </summary>
public class AgentLayerTests
{
    /// <summary>
    /// Tests that the manifest is written back exactly as Node's <c>JSON.stringify(m, null, 2)</c>
    /// wrote it, so a project whose manifest lost nothing reads as unchanged.
    /// </summary>
    [Fact]
    public async Task ToNodeJson_Writes_The_Committed_Manifest_Byte_For_Byte()
    {
        var path = CustomizeAppSettingsTests.FindTemplateFile(".agents", "agents-sync.json");
        var text = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(text, CreateProjectGenerator.ToNodeJson(JsonNode.Parse(text)!));
    }

    /// <summary>
    /// Tests that the manifest drops the files under an excluded directory name, compared whole, and
    /// keeps everything else, its other keys included.
    /// </summary>
    [Fact]
    public async Task PruneSyncManifest_Drops_Only_Files_Under_An_Excluded_Name()
    {
        var dir = CreateTempDir();
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, ".agents"));
            var manifest = Path.Combine(dir, ".agents", "agents-sync.json");
            await File.WriteAllTextAsync(manifest, """
                {
                  "commandSkills": [],
                  "files": [
                    ".agents/skills/seo/SKILL.md",
                    ".agents/skills/seo-tools/SKILL.md",
                    ".agents/skills/new-project/refs/a.md",
                    ".codex/agents/seo.toml",
                    "opencode.json"
                  ]
                }

                """.ReplaceLineEndings("\n"), TestContext.Current.CancellationToken);

            await CreateProjectGenerator.PruneSyncManifestAsync(dir, ["seo", "new-project"]);

            var files = JsonNode.Parse(await File.ReadAllTextAsync(manifest, TestContext.Current.CancellationToken))!["files"]!.AsArray().Select(f => f!.GetValue<string>());
            Assert.Equal([".agents/skills/seo-tools/SKILL.md", ".codex/agents/seo.toml", "opencode.json"], files);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>
    /// Tests that Codex can read a generated project's guides whole: it joins the <c>AGENTS.md</c> of
    /// every directory from the root down to where it starts and drops whatever passes
    /// <c>harnesses.codex.projectDocMaxBytes</c>. The nested guides sit side by side, so the longest
    /// chain is the embedded root guide plus the largest of them.
    /// </summary>
    [Theory]
    [InlineData("multi-tenant")]
    [InlineData("user-facing")]
    public async Task Generated_Guides_Fit_What_Codex_Reads(string templateName)
    {
        var template = ProjectTemplate.Find(templateName);
        var root = Path.GetDirectoryName(CustomizeAppSettingsTests.FindTemplateFile("agentic.config.json"))!;
        var config = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(root, "agentic.config.json"), TestContext.Current.CancellationToken))!;
        var cap = config["harnesses"]?["codex"]?["projectDocMaxBytes"]?.GetValue<long>() ?? 131072;

        long rootGuide;
        using (var stream = typeof(CreateProjectGenerator).Assembly.GetManifestResourceStream($"EasyForNetTool.{template.AgentsResource}")!)
            rootGuide = stream.Length;

        // a nested guide the overlay replaces is measured as the overlay's
        string Shipped(params string[] parts)
        {
            var overlay = Path.Combine([root, "src", template.Name, "overlay", .. parts]);
            return File.Exists(overlay) ? overlay : Path.Combine([root, .. parts]);
        }
        var nested = new[]
        {
            Shipped(".claude", "AGENTS.md"),
            Shipped("scripts", "AGENTS.md"),
            Path.Combine(root, "src", template.Name, "frontend", "web", "AGENTS.md"),
        }.Where(File.Exists).Select(f => new FileInfo(f).Length).DefaultIfEmpty(0).Max();

        Assert.True(rootGuide + nested <= cap, $"{template.AgentsResource} ({rootGuide} bytes) and its largest nested guide ({nested} bytes) pass Codex's {cap}-byte limit.");
    }

    /// <summary>
    /// Tests that each template's agentic layer, laid out as the generator lays it out (copied with
    /// the exclusions, the overlay applied, the manifest pruned, the namespace rewritten), passes the
    /// project's own <c>agents:sync --check</c>, and that no left-out skill reaches any harness.
    /// </summary>
    [Theory]
    [InlineData("multi-tenant")]
    [InlineData("user-facing")]
    public async Task Generated_Agent_Layer_Matches_What_Its_Own_Sync_Writes(string templateName)
    {
        Assert.SkipUnless(NodeIsAvailable(), "node is not on the PATH, so agents:sync cannot run here.");
        var template = ProjectTemplate.Find(templateName);
        var root = Path.GetDirectoryName(CustomizeAppSettingsTests.FindTemplateFile("agentic.config.json"))!;
        var dir = CreateTempDir();
        try
        {
            CreateProjectGenerator.CopyAgentLayer(root, dir, template);
            CopyTree(Path.Combine(root, "scripts"), Path.Combine(dir, "scripts"));
            foreach (var file in new[] { "agentic.config.json", ".mcp.json" })
                File.Copy(Path.Combine(root, file), Path.Combine(dir, file));
            CreateProjectGenerator.ApplyOverlay(Path.Combine(root, "src", template.Name), dir);
            await CreateProjectGenerator.WriteAppsAsync(Path.Combine(dir, "agentic.config.json"), template);
            await CreateProjectGenerator.PruneSyncManifestAsync(dir, CreateProjectGenerator.AgentLayerExclusions(template));
            await CreateProjectGenerator.RewriteAgentDocsAsync(dir, "Backend", "Demo");

            var (exitCode, output) = await RunAsync("node", ["scripts/agents-sync.mjs", "--check"], dir);
            Assert.True(exitCode == 0, output);

            var excluded = CreateProjectGenerator.AgentLayerExclusions(template);
            foreach (var skills in new[] { Path.Combine(dir, ".claude", "skills"), Path.Combine(dir, ".agents", "skills") })
                Assert.DoesNotContain(Directory.GetDirectories(skills).Select(Path.GetFileName), excluded.Contains);
            var manifest = await File.ReadAllTextAsync(Path.Combine(dir, ".agents", "agents-sync.json"), TestContext.Current.CancellationToken);
            Assert.DoesNotContain(excluded, name => manifest.Contains($"/{name}/"));

            // the copies name the project's namespace, as their rewritten sources do
            var copies = new[] { ".agents", ".codex", ".opencode" }
                .SelectMany(d => Directory.EnumerateFiles(Path.Combine(dir, d), "*.*", SearchOption.AllDirectories))
                .Where(f => f.EndsWith(".md") || f.EndsWith(".toml"))
                .ToList();
            Assert.DoesNotContain(copies, f => File.ReadAllText(f).Contains("Backend."));
            Assert.Contains(copies, f => File.ReadAllText(f).Contains("Demo."));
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
