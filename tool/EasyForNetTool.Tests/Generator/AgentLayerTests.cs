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
        var path = CustomizeAppSettingsTests.FindTemplateFile(CreateProjectGenerator.SyncManifest);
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
            var manifest = Path.Combine(dir, CreateProjectGenerator.SyncManifest);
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

            await CreateProjectGenerator.PruneSyncManifestAsync(dir, ["seo", "new-project"], HarnessSelection.All);

            var files = JsonNode.Parse(await File.ReadAllTextAsync(manifest, TestContext.Current.CancellationToken))!["files"]!.AsArray().Select(f => f!.GetValue<string>());
            Assert.Equal([".agents/skills/seo-tools/SKILL.md", ".codex/agents/seo.toml", "opencode.json"], files);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>
    /// Tests that the manifest drops every file of a harness that is off - Codex's under
    /// <c>.agents</c> and <c>.codex</c>, OpenCode's under <c>.opencode</c> and <c>opencode.json</c> -
    /// matching the first path segment whole, and keeps the rest and the other keys.
    /// </summary>
    [Theory]
    [InlineData("claude", new[] { ".agents-sync.json", ".agentsx/a.md", ".claude/settings.json" })]
    [InlineData("codex", new[] { ".agents-sync.json", ".agents/skills/a/SKILL.md", ".agentsx/a.md", ".claude/settings.json", ".codex/hooks.json" })]
    [InlineData("opencode", new[] { ".agents-sync.json", ".agentsx/a.md", ".claude/settings.json", ".opencode/plugins/efn-guards.js", "opencode.json" })]
    [InlineData("all", new[] { ".agents-sync.json", ".agents/skills/a/SKILL.md", ".agentsx/a.md", ".claude/settings.json", ".codex/hooks.json", ".opencode/plugins/efn-guards.js", "opencode.json" })]
    public async Task PruneSyncManifest_Drops_The_Files_Of_A_Harness_That_Is_Off(string harness, string[] expected)
    {
        var dir = CreateTempDir();
        try
        {
            var manifest = Path.Combine(dir, CreateProjectGenerator.SyncManifest);
            await File.WriteAllTextAsync(manifest, """
                {
                  "agents": {
                    "subagents": [
                      "a"
                    ]
                  },
                  "commandSkills": [
                    "feature"
                  ],
                  "files": [
                    ".agents-sync.json",
                    ".agents/skills/a/SKILL.md",
                    ".agentsx/a.md",
                    ".claude/settings.json",
                    ".codex/hooks.json",
                    ".opencode/plugins/efn-guards.js",
                    "opencode.json"
                  ]
                }

                """.ReplaceLineEndings("\n"), TestContext.Current.CancellationToken);

            await CreateProjectGenerator.PruneSyncManifestAsync(dir, [], HarnessSelection.Parse(harness));

            var json = JsonNode.Parse(await File.ReadAllTextAsync(manifest, TestContext.Current.CancellationToken))!;
            Assert.Equal(expected, json["files"]!.AsArray().Select(f => f!.GetValue<string>()));
            Assert.Equal("a", json["agents"]!["subagents"]![0]!.GetValue<string>());
            Assert.Equal("feature", json["commandSkills"]![0]!.GetValue<string>());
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
    /// Tests that each template's agentic layer, laid out as the generator lays it out for each
    /// choice of harnesses (copied with the exclusions and only the harnesses asked for, the overlay
    /// applied, <c>harnesses.enabled</c> written, the manifest pruned, the namespace rewritten), has
    /// the folders of exactly those harnesses, passes the project's own <c>agents:sync --check</c> and engine tests,
    /// and that no left-out skill reaches any harness.
    /// </summary>
    [Theory]
    [MemberData(nameof(TemplatesAndHarnesses))]
    public async Task Generated_Agent_Layer_Matches_What_Its_Own_Sync_Writes(string templateName, string harness)
    {
        Assert.SkipUnless(NodeIsAvailable(), "node is not on the PATH, so agents:sync cannot run here.");
        var template = ProjectTemplate.Find(templateName);
        var harnesses = HarnessSelection.Parse(harness);
        var root = Path.GetDirectoryName(CustomizeAppSettingsTests.FindTemplateFile("agentic.config.json"))!;
        var dir = CreateTempDir();
        try
        {
            CreateProjectGenerator.CopyAgentLayer(root, dir, template, harnesses);
            CopyTree(Path.Combine(root, "scripts"), Path.Combine(dir, "scripts"));
            foreach (var file in new[] { "agentic.config.json", ".mcp.json" })
                File.Copy(Path.Combine(root, file), Path.Combine(dir, file));
            CreateProjectGenerator.ApplyOverlay(Path.Combine(root, "src", template.Name), dir, harnesses);
            var config = Path.Combine(dir, "agentic.config.json");
            await CreateProjectGenerator.WriteAppsAsync(config, template);
            await CreateProjectGenerator.WriteHarnessesAsync(config, harnesses);
            await CreateProjectGenerator.PruneSyncManifestAsync(dir, CreateProjectGenerator.AgentLayerExclusions(template), harnesses);
            await CreateProjectGenerator.RewriteAgentDocsAsync(dir, "Backend", "Demo");

            // .claude and the manifest always; each other harness's folders exactly when it is on
            Assert.True(Directory.Exists(Path.Combine(dir, ".claude")));
            Assert.True(File.Exists(Path.Combine(dir, CreateProjectGenerator.SyncManifest)));
            Assert.Equal(harnesses.Codex, Directory.Exists(Path.Combine(dir, ".agents")));
            Assert.Equal(harnesses.Codex, Directory.Exists(Path.Combine(dir, ".codex")));
            Assert.Equal(harnesses.OpenCode, Directory.Exists(Path.Combine(dir, ".opencode")));
            Assert.Equal(harnesses.OpenCode, File.Exists(Path.Combine(dir, "opencode.json")));

            var (exitCode, output) = await RunAsync("node", ["scripts/agents-sync.mjs", "--check"], dir);
            Assert.True(exitCode == 0, output);

            // the engine tests that read this layer run in the project too (its CI runs them), with the
            // harnesses it has: once per template is enough, for the default choice
            if (harness == "claude")
            {
                foreach (var suite in new[] { "agents-sync", "harness" })
                {
                    var (suiteExitCode, suiteOutput) = await RunAsync("node", ["scripts/test.mjs", suite], dir);
                    Assert.True(suiteExitCode == 0, suiteOutput);
                }
            }

            var excluded = CreateProjectGenerator.AgentLayerExclusions(template);
            foreach (var skills in new[] { Path.Combine(dir, ".claude", "skills"), Path.Combine(dir, ".agents", "skills") }.Where(Directory.Exists))
                Assert.DoesNotContain(Directory.GetDirectories(skills).Select(Path.GetFileName), excluded.Contains);
            var manifest = await File.ReadAllTextAsync(Path.Combine(dir, CreateProjectGenerator.SyncManifest), TestContext.Current.CancellationToken);
            Assert.DoesNotContain(excluded, name => manifest.Contains($"/{name}/"));

            // .claude and every copy present name the project's namespace, as the rewritten sources do
            foreach (var folder in new[] { ".claude", ".agents", ".codex", ".opencode" }.Select(d => Path.Combine(dir, d)).Where(Directory.Exists))
            {
                var docs = Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories)
                    .Where(f => f.EndsWith(".md") || f.EndsWith(".toml"))
                    .ToList();
                Assert.DoesNotContain(docs, f => File.ReadAllText(f).Contains("Backend."));
                Assert.Contains(docs, f => File.ReadAllText(f).Contains("Demo."));
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>Every template, with each choice of harnesses <c>--harness</c> offers.</summary>
    public static TheoryData<string, string> TemplatesAndHarnesses()
    {
        var data = new TheoryData<string, string>();
        foreach (var template in ProjectTemplate.All)
            foreach (var harness in new[] { "claude", "claude,codex", "claude,opencode", "all" })
                data.Add(template.Name, harness);
        return data;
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
