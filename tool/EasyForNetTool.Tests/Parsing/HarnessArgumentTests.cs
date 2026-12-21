using EasyForNetTool.Generator;
using EasyForNetTool.Parsing;

namespace EasyForNetTool.Tests.Parsing;

/// <summary>
/// Unit tests for the <c>-H</c> / <c>--harness</c> option of the createproject command.
/// </summary>
public class HarnessArgumentTests
{
    /// <summary>
    /// Tests that a project is set up for Claude Code alone when no harness is named.
    /// </summary>
    [Fact]
    public void Should_Default_To_Claude_Only()
    {
        var argument = (CreateProjectArgument)new ArgumentParser().Parse(["cp", "-n", "demo"]);

        Assert.Equal("claude", argument.Harness);
        Assert.Equal(HarnessSelection.ClaudeOnly, argument.SelectedHarnesses);
        Assert.Empty(argument.SelectedHarnesses.Enabled);
    }

    /// <summary>
    /// Tests that either spelling of the option is read, that Claude Code is added when left out,
    /// that <c>all</c> turns every harness on, and that case and spaces around names do not matter.
    /// </summary>
    [Theory]
    [InlineData("-H", "claude", "claude")]
    [InlineData("--harness", "codex", "claude,codex")]
    [InlineData("-H", "opencode", "claude,opencode")]
    [InlineData("-H", "claude,codex", "claude,codex")]
    [InlineData("--harness", "opencode,codex", "claude,codex,opencode")]
    [InlineData("-H", "all", "claude,codex,opencode")]
    [InlineData("-H", "claude,all", "claude,codex,opencode")]
    [InlineData("--harness", " Claude , CODEX ", "claude,codex")]
    [InlineData("-H", "codex,codex", "claude,codex")]
    public void Should_Parse_Harness(string option, string value, string expected)
    {
        var argument = (CreateProjectArgument)new ArgumentParser().Parse(["cp", "-n", "demo", option, value]);

        Assert.Equal(expected, argument.Harness);
    }

    /// <summary>
    /// Tests that the selection lists the enabled harnesses as <c>harnesses.enabled</c> does: Codex
    /// before OpenCode, Claude Code never.
    /// </summary>
    [Fact]
    public void Enabled_Lists_Codex_Before_OpenCode()
    {
        var argument = (CreateProjectArgument)new ArgumentParser().Parse(["cp", "-n", "demo", "-H", "opencode,codex"]);

        Assert.Equal(["codex", "opencode"], argument.SelectedHarnesses.Enabled);
    }

    /// <summary>
    /// Tests that an unknown harness is refused with a message naming every valid value.
    /// </summary>
    [Theory]
    [InlineData("cursor")]
    [InlineData("claude,cursor")]
    public void Should_Refuse_An_Unknown_Harness(string value)
    {
        var ex = Assert.Throws<UserFriendlyException>(() => new ArgumentParser().Parse(["cp", "-n", "demo", "-H", value]));

        Assert.Contains("cursor", ex.Message);
        foreach (var name in HarnessSelection.ValidNames)
            Assert.Contains(name, ex.Message);
    }

    /// <summary>
    /// Tests that the lower-case <c>-h</c> is not taken as the harness option: it stays the help flag.
    /// </summary>
    [Fact]
    public void Lower_Case_H_Is_Not_The_Harness_Option()
    {
        Assert.Throws<UserFriendlyException>(() => new ArgumentParser().Parse(["cp", "-n", "demo", "-h", "codex"]));
    }
}
