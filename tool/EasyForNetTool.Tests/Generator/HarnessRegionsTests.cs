using System.Text.RegularExpressions;
using EasyForNetTool.Generator;

namespace EasyForNetTool.Tests.Generator;

/// <summary>
/// Tests for <see cref="CreateProjectGenerator.ApplyHarnessRegions"/> and the harness markers in the
/// embedded <c>AGENTS.md</c> and <c>README.md</c> of every template: a generated project's documents
/// describe only the harnesses it was generated for, and no marker reaches it.
/// </summary>
public class HarnessRegionsTests
{
    /// <summary>The heading of the README section that names Codex and OpenCode whatever the selection, with the setup for each.</summary>
    private const string AddLaterHeading = "### Turning Codex or OpenCode on or off";

    /// <summary>A document with a region of each kind, its line endings LF even where this file is checked out with CRLF.</summary>
    private static readonly string Document = """
        # Guide
        Claude Code reads this.
        <!-- efn:harness:codex:start -->
        Codex reads this.
        <!-- efn:harness:codex:end -->
          <!-- efn:harness:opencode:start -->
        OpenCode reads this.
          <!-- efn:harness:opencode:end -->
        <!-- efn:harness:any:start -->
        Another harness is on.
        <!-- efn:harness:any:end -->
        <!-- efn:harness:none:start -->
        Claude Code alone.
        <!-- efn:harness:none:end -->
        The end.

        """.ReplaceLineEndings("\n");

    /// <summary>
    /// Tests that each selection keeps exactly its regions' lines and drops every marker line.
    /// </summary>
    [Theory]
    [InlineData("claude", new[] { "Claude Code alone." })]
    [InlineData("claude,codex", new[] { "Codex reads this.", "Another harness is on." })]
    [InlineData("claude,opencode", new[] { "OpenCode reads this.", "Another harness is on." })]
    [InlineData("all", new[] { "Codex reads this.", "OpenCode reads this.", "Another harness is on." })]
    public void Keeps_The_Regions_Of_The_Selection_And_No_Marker(string selection, string[] regionLines)
    {
        var result = CreateProjectGenerator.ApplyHarnessRegions(Document, HarnessSelection.Parse(selection), "doc.md");

        Assert.Equal(string.Join('\n', ["# Guide", "Claude Code reads this.", .. regionLines, "The end.", ""]), result);
    }

    /// <summary>
    /// Tests that CRLF line endings are kept on the lines that stay.
    /// </summary>
    [Fact]
    public void Keeps_Crlf_Line_Endings()
    {
        var text = "a\r\n<!-- efn:harness:codex:start -->\r\nb\r\n<!-- efn:harness:codex:end -->\r\nc\r\n";

        Assert.Equal("a\r\nc\r\n", CreateProjectGenerator.ApplyHarnessRegions(text, HarnessSelection.ClaudeOnly, "doc.md"));
        Assert.Equal("a\r\nb\r\nc\r\n", CreateProjectGenerator.ApplyHarnessRegions(text, HarnessSelection.All, "doc.md"));
    }

    /// <summary>
    /// Tests that an unclosed, unopened, mismatched, nested, unknown or malformed marker throws
    /// rather than leaving text in or out silently.
    /// </summary>
    [Theory]
    [InlineData("<!-- efn:harness:codex:start -->\nx\n")]
    [InlineData("x\n<!-- efn:harness:codex:end -->\n")]
    [InlineData("<!-- efn:harness:codex:start -->\nx\n<!-- efn:harness:opencode:end -->\n")]
    [InlineData("<!-- efn:harness:any:start -->\n<!-- efn:harness:codex:start -->\nx\n<!-- efn:harness:codex:end -->\n<!-- efn:harness:any:end -->\n")]
    [InlineData("<!-- efn:harness:claude:start -->\nx\n<!-- efn:harness:claude:end -->\n")]
    [InlineData("text <!-- efn:harness:codex:start -->\nx\n<!-- efn:harness:codex:end -->\n")]
    [InlineData("<!-- efn:harness:codex:begin -->\nx\n")]
    public void Throws_On_A_Bad_Marker(string text)
    {
        Assert.Throws<InvalidOperationException>(() => CreateProjectGenerator.ApplyHarnessRegions(text, HarnessSelection.All, "doc.md"));
    }

    /// <summary>
    /// Tests that every embedded document holds balanced, known markers - it renders for every
    /// selection without throwing - and that it has some, so the checks below are not vacuous.
    /// </summary>
    [Theory]
    [MemberData(nameof(Documents))]
    public void Embedded_Documents_Have_Balanced_Harness_Markers(string resource)
    {
        foreach (var selection in Selections)
            CreateProjectGenerator.RenderEmbeddedDocument(resource, HarnessSelection.Parse(selection));

        var rendered = CreateProjectGenerator.RenderEmbeddedDocument(resource, HarnessSelection.All);
        Assert.DoesNotContain("efn:harness", rendered);
        Assert.Contains("efn:harness:codex:start", ReadRaw(resource));
        Assert.Contains("efn:harness:opencode:start", ReadRaw(resource));
    }

    /// <summary>
    /// Tests what each template's generated <c>AGENTS.md</c> and <c>README.md</c> say for each
    /// selection: no marker survives; outside the README's "Turning Codex or OpenCode on or off" section (its
    /// heading to the next heading), a harness that is off is named nowhere - no "codex" or
    /// "opencode" in any case, which also covers <c>.codex/</c>, <c>opencode.json</c> and the install
    /// commands; a harness keeps its passages there exactly when it is on; and no removed region leaves two blank lines
    /// in a row or a heading with nothing under it.
    /// </summary>
    [Theory]
    [MemberData(nameof(DocumentsAndSelections))]
    public void Generated_Documents_Name_Only_The_Harnesses_That_Are_On(string resource, string selection)
    {
        var harnesses = HarnessSelection.Parse(selection);
        // line endings normalised, so the blank-line checks mean the same on a CRLF checkout
        var text = CreateProjectGenerator.RenderEmbeddedDocument(resource, harnesses).ReplaceLineEndings("\n");
        var isReadme = resource.EndsWith("-readme.md", StringComparison.Ordinal);

        Assert.DoesNotContain("efn:harness", text);
        Assert.DoesNotContain("\n\n\n", text);
        Assert.DoesNotMatch(new Regex(@"(?m)^#+ .*\n\n#+ "), text);

        var outside = text;
        if (isReadme)
        {
            var start = text.IndexOf(AddLaterHeading, StringComparison.Ordinal);
            Assert.True(start >= 0, $"{resource} has no '{AddLaterHeading}' section.");
            var end = Regex.Match(text[(start + AddLaterHeading.Length)..], @"(?m)^#{1,3} ");
            var section = end.Success ? text.Substring(start, AddLaterHeading.Length + end.Index) : text[start..];
            Assert.Contains("pnpm agents:enable codex", section);
            Assert.Contains("pnpm agents:disable", section);
            // the setup a harness turned on later needs, which the rest of the README describes only when it was on from the start
            Assert.Contains("npm install -g @openai/codex", section);
            Assert.Contains("`/hooks`", section);
            Assert.Contains("pnpm agent codex", section);
            Assert.Contains("npm install -g opencode-ai", section);
            Assert.Contains("pnpm agent opencode", section);
            outside = text.Replace(section, string.Empty);
        }

        AssertNamed(outside, "codex", harnesses.Codex, resource, selection);
        AssertNamed(outside, "opencode", harnesses.OpenCode, resource, selection);

        string[] codexPassages = isReadme ? ["npm install -g @openai/codex", ".codex/hooks.json", "pnpm agent codex"] : [".codex/hooks.json", ".codex/config.toml", "`$<command>`"];
        string[] openCodePassages = isReadme ? ["npm install -g opencode-ai", ".opencode/plugins/efn-guards.js"] : [".opencode/plugins/efn-guards.js", "opencode.json"];
        foreach (var passage in codexPassages)
            Assert.Equal(harnesses.Codex, outside.Contains(passage, StringComparison.Ordinal));
        foreach (var passage in openCodePassages)
            Assert.Equal(harnesses.OpenCode, outside.Contains(passage, StringComparison.Ordinal));
        if (!isReadme)
            Assert.Contains(".agents-sync.json", text);
    }

    /// <summary>The <c>--harness</c> values a project can be generated with.</summary>
    private static readonly string[] Selections = ["claude", "claude,codex", "claude,opencode", "all"];

    /// <summary>The embedded <c>AGENTS.md</c> and <c>README.md</c> of every template.</summary>
    public static TheoryData<string> Documents() =>
        new(ProjectTemplate.All.SelectMany(t => new[] { t.AgentsResource, t.ReadmeResource }));

    /// <summary>Every embedded document paired with every selection.</summary>
    public static TheoryData<string, string> DocumentsAndSelections()
    {
        var data = new TheoryData<string, string>();
        foreach (var template in ProjectTemplate.All)
            foreach (var resource in new[] { template.AgentsResource, template.ReadmeResource })
                foreach (var selection in Selections)
                    data.Add(resource, selection);
        return data;
    }

    private static void AssertNamed(string text, string harness, bool isOn, string resource, string selection)
    {
        var named = text.Contains(harness, StringComparison.OrdinalIgnoreCase);
        Assert.True(named == isOn, $"{resource} for --harness {selection} {(isOn ? "never names" : "names")} '{harness}'{(isOn ? "" : " outside the add-later section")}.");
    }

    private static string ReadRaw(string resource)
    {
        using var stream = typeof(CreateProjectGenerator).Assembly.GetManifestResourceStream($"EasyForNetTool.{resource}")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
