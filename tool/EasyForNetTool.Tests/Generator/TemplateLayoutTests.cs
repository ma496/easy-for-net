using System.Text.Json;
using System.Text.Json.Nodes;
using EasyForNetTool.Generator;

namespace EasyForNetTool.Tests.Generator;

/// <summary>
/// Unit tests for what differs per template in a generated project: the overlay copied over the
/// shared root files and the <c>apps</c> entry written to <c>agentic.config.json</c>.
/// </summary>
public class TemplateLayoutTests
{
    /// <summary>
    /// Tests that an overlay file replaces the shared file at the same path and a new one is added.
    /// </summary>
    [Fact]
    public async Task ApplyOverlay_Replaces_And_Adds_Files()
    {
        var dir = CreateTempDir();
        try
        {
            var template = Path.Combine(dir, "template");
            var target = Path.Combine(dir, "target");
            Directory.CreateDirectory(Path.Combine(template, "overlay", "docker"));
            Directory.CreateDirectory(Path.Combine(target, "docker"));
            await File.WriteAllTextAsync(Path.Combine(template, "overlay", "docker", "Caddyfile"), "overlay", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(template, "overlay", "extra.txt"), "added", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(target, "docker", "Caddyfile"), "shared", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(target, "kept.txt"), "kept", TestContext.Current.CancellationToken);

            CreateProjectGenerator.ApplyOverlay(template, target, HarnessSelection.All);

            Assert.Equal("overlay", await File.ReadAllTextAsync(Path.Combine(target, "docker", "Caddyfile"), TestContext.Current.CancellationToken));
            Assert.Equal("added", await File.ReadAllTextAsync(Path.Combine(target, "extra.txt"), TestContext.Current.CancellationToken));
            Assert.Equal("kept", await File.ReadAllTextAsync(Path.Combine(target, "kept.txt"), TestContext.Current.CancellationToken));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>
    /// Tests that a template with no overlay leaves the project untouched.
    /// </summary>
    [Fact]
    public void ApplyOverlay_Without_An_Overlay_Does_Nothing()
    {
        var dir = CreateTempDir();
        try
        {
            CreateProjectGenerator.ApplyOverlay(Path.Combine(dir, "template"), dir, HarnessSelection.All);

            Assert.Empty(Directory.GetFileSystemEntries(dir));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>
    /// Tests that an overlay's copies for a harness that is off stay out of the project, while its
    /// other files, <c>.claude</c> included, and the copies of a harness that is on still land.
    /// </summary>
    [Fact]
    public async Task ApplyOverlay_Skips_The_Copies_Of_A_Harness_That_Is_Off()
    {
        var dir = CreateTempDir();
        try
        {
            var template = Path.Combine(dir, "template");
            var target = Path.Combine(dir, "target");
            Directory.CreateDirectory(target);
            foreach (var file in new[] { ".claude/agents/a.md", ".agents/skills/a/SKILL.md", ".codex/agents/a.toml", ".opencode/agents/a.md", "opencode.json", "docker/Caddyfile" })
            {
                var path = Path.Combine(template, "overlay", file);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, "overlay", TestContext.Current.CancellationToken);
            }

            CreateProjectGenerator.ApplyOverlay(template, target, new HarnessSelection(Codex: false, OpenCode: true));

            Assert.True(File.Exists(Path.Combine(target, ".claude", "agents", "a.md")));
            Assert.True(File.Exists(Path.Combine(target, "docker", "Caddyfile")));
            Assert.True(File.Exists(Path.Combine(target, ".opencode", "agents", "a.md")));
            Assert.True(File.Exists(Path.Combine(target, "opencode.json")));
            Assert.False(Directory.Exists(Path.Combine(target, ".agents")));
            Assert.False(Directory.Exists(Path.Combine(target, ".codex")));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>
    /// Tests that <c>harnesses.enabled</c> lists the harnesses asked for besides Claude Code, Codex
    /// first, keeps the rest of <c>harnesses</c>, and leaves the file as <c>WriteApps</c> writes it.
    /// </summary>
    [Theory]
    [InlineData("claude", new string[0])]
    [InlineData("claude,codex", new[] { "codex" })]
    [InlineData("opencode", new[] { "opencode" })]
    [InlineData("all", new[] { "codex", "opencode" })]
    public async Task WriteHarnesses_Writes_The_Enabled_Harnesses(string value, string[] expected)
    {
        var dir = CreateTempDir();
        try
        {
            var path = Path.Combine(dir, "agentic.config.json");
            File.Copy(CustomizeAppSettingsTests.FindTemplateFile("agentic.config.json"), path);

            await CreateProjectGenerator.WriteHarnessesAsync(path, HarnessSelection.Parse(value));

            var text = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
            using var doc = JsonDocument.Parse(text);
            var harnesses = doc.RootElement.GetProperty("harnesses");
            Assert.Equal(expected, harnesses.GetProperty("enabled").EnumerateArray().Select(e => e.GetString()!));
            Assert.Equal(131072, harnesses.GetProperty("codex").GetProperty("projectDocMaxBytes").GetInt32());
            Assert.True(doc.RootElement.TryGetProperty("departments", out _));
            Assert.DoesNotContain("\\u", text);
            Assert.EndsWith("}\n", text);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>
    /// Tests that a config with no <c>harnesses</c> object gains one holding <c>enabled</c>.
    /// </summary>
    [Fact]
    public async Task WriteHarnesses_Adds_The_Harnesses_Object_When_Missing()
    {
        var dir = CreateTempDir();
        try
        {
            var path = Path.Combine(dir, "agentic.config.json");
            await File.WriteAllTextAsync(path, "{ \"project\": { \"name\": \"demo\" } }\n", TestContext.Current.CancellationToken);

            await CreateProjectGenerator.WriteHarnessesAsync(path, HarnessSelection.Parse("codex"));

            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
            Assert.Equal(["codex"], doc.RootElement.GetProperty("harnesses").GetProperty("enabled").EnumerateArray().Select(e => e.GetString()!));
            Assert.Equal("demo", doc.RootElement.GetProperty("project").GetProperty("name").GetString());
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>
    /// Tests that the template repository's <c>apps</c> list becomes the one application of the
    /// generated layout, with the template's development hosts, and that the rest of the file survives.
    /// </summary>
    [Theory]
    [InlineData("multi-tenant", "app.localhost")]
    [InlineData("user-facing", "localhost")]
    public async Task WriteApps_Writes_The_Generated_Layout(string templateName, string firstHost)
    {
        var dir = CreateTempDir();
        try
        {
            var path = Path.Combine(dir, "agentic.config.json");
            File.Copy(CustomizeAppSettingsTests.FindTemplateFile("agentic.config.json"), path);

            await CreateProjectGenerator.WriteAppsAsync(path, ProjectTemplate.Find(templateName));

            var text = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
            using var doc = JsonDocument.Parse(text);
            var apps = doc.RootElement.GetProperty("apps");
            Assert.Equal(1, apps.GetArrayLength());
            Assert.Equal("src/backend", apps[0].GetProperty("backend").GetString());
            Assert.Equal("src/frontend/web", apps[0].GetProperty("web").GetString());
            Assert.Equal(firstHost, apps[0].GetProperty("devHosts")[0].GetString());
            Assert.True(doc.RootElement.TryGetProperty("departments", out _));
            var skills = doc.RootElement.GetProperty("skills").EnumerateArray().Select(s => s.GetProperty("skill").GetString()).ToList();
            Assert.Contains("backend-endpoint", skills);
            Assert.Empty(skills.Intersect(ProjectTemplate.Find(templateName).ExcludedSkills));
            Assert.DoesNotContain("\\u", text);
            Assert.EndsWith("}\n", text);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>
    /// Tests that a project starts with the opt-in git commands closed to agents, whatever the template
    /// repository opens for itself, and that the other hook rules survive.
    /// </summary>
    [Theory]
    [InlineData("multi-tenant")]
    [InlineData("user-facing")]
    public async Task WriteApps_Closes_The_Opt_In_Git_Commands(string templateName)
    {
        var dir = CreateTempDir();
        try
        {
            var path = Path.Combine(dir, "agentic.config.json");
            var config = JsonNode.Parse(await File.ReadAllTextAsync(CustomizeAppSettingsTests.FindTemplateFile("agentic.config.json"), TestContext.Current.CancellationToken))!;
            config["hooks"]!["allowLocalMerge"] = true;
            config["hooks"]!["allowBranchForceDelete"] = true;
            await File.WriteAllTextAsync(path, config.ToJsonString(), TestContext.Current.CancellationToken);

            await CreateProjectGenerator.WriteAppsAsync(path, ProjectTemplate.Find(templateName));

            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
            var hooks = doc.RootElement.GetProperty("hooks");
            Assert.False(hooks.GetProperty("allowLocalMerge").GetBoolean());
            Assert.False(hooks.GetProperty("allowBranchForceDelete").GetBoolean());
            Assert.NotEqual(0, hooks.GetProperty("deniedCommands").GetArrayLength());
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>
    /// Tests that a project starts with no accepted advisory, whatever the template repository accepts.
    /// </summary>
    [Theory]
    [InlineData("multi-tenant")]
    [InlineData("user-facing")]
    public async Task WriteApps_Empties_The_Accepted_Advisories(string templateName)
    {
        var dir = CreateTempDir();
        try
        {
            var path = Path.Combine(dir, "agentic.config.json");
            var config = JsonNode.Parse(await File.ReadAllTextAsync(CustomizeAppSettingsTests.FindTemplateFile("agentic.config.json"), TestContext.Current.CancellationToken))!;
            config["audit"]!["accepted"] = new JsonArray(new JsonObject { ["id"] = "GHSA-aaaa-bbbb-cccc", ["reason"] = "ours", ["expires"] = "2099-01-01" });
            await File.WriteAllTextAsync(path, config.ToJsonString(), TestContext.Current.CancellationToken);

            await CreateProjectGenerator.WriteAppsAsync(path, ProjectTemplate.Find(templateName));

            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
            Assert.Equal(0, doc.RootElement.GetProperty("audit").GetProperty("accepted").GetArrayLength());
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    /// <summary>
    /// Tests that the tool carries each template's AGENTS.md and README.md, and the shared CLAUDE.md, which the generator writes
    /// out by resource name: a missing one would fail only when a project is created.
    /// </summary>
    [Theory]
    [InlineData("multi-tenant")]
    [InlineData("user-facing")]
    public void Embedded_Files_Exist_For_Every_Template(string templateName)
    {
        var template = ProjectTemplate.Find(templateName);
        var assembly = typeof(CreateProjectGenerator).Assembly;
        var names = assembly.GetManifestResourceNames();

        Assert.Contains($"EasyForNetTool.{template.AgentsResource}", names);
        Assert.Contains($"EasyForNetTool.{ProjectTemplate.ClaudeResource}", names);
        Assert.Contains($"EasyForNetTool.{template.ReadmeResource}", names);
        Assert.Contains($"EasyForNetTool.{ProjectTemplate.DependabotResource}", names);
    }

    /// <summary>
    /// Tests that each template's example pages are where the generator deletes them from, so moving
    /// them without updating <see cref="ProjectTemplate.ExamplePagesPath"/> fails here rather than
    /// shipping them silently in every generated project.
    /// </summary>
    [Theory]
    [InlineData("multi-tenant")]
    [InlineData("user-facing")]
    public void ExamplePagesPath_Exists_In_The_Template(string templateName)
    {
        var template = ProjectTemplate.Find(templateName);
        var root = Path.GetDirectoryName(CustomizeAppSettingsTests.FindTemplateFile("agentic.config.json"))!;

        var path = Path.Combine([root, "src", template.Name, "frontend", "web", .. template.ExamplePagesPath]);

        Assert.True(Directory.Exists(path), $"{path} does not exist.");
    }

    private static string CreateTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "efn-template-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
