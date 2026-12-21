namespace EasyForNetTool.Generator;

/// <summary>
/// The coding-agent harnesses a generated project is set up for. Claude Code is always on, since
/// <c>.claude</c> is the source every other harness's copy is written from; Codex and OpenCode are
/// on only when asked for, and become <c>harnesses.enabled</c> in the project's
/// <c>agentic.config.json</c>.
/// </summary>
/// <param name="Codex">Whether the Codex copies (<c>.agents</c>, <c>.codex</c>) ship.</param>
/// <param name="OpenCode">Whether the OpenCode copies (<c>.opencode</c>, <c>opencode.json</c>) ship.</param>
public sealed record HarnessSelection(bool Codex, bool OpenCode)
{
    /// <summary>The name of Claude Code, always on.</summary>
    public const string ClaudeName = "claude";

    /// <summary>The name of Codex, in <c>--harness</c> and in <c>harnesses.enabled</c>.</summary>
    public const string CodexName = "codex";

    /// <summary>The name of OpenCode, in <c>--harness</c> and in <c>harnesses.enabled</c>.</summary>
    public const string OpenCodeName = "opencode";

    /// <summary>The value of <c>--harness</c> that turns every harness on.</summary>
    public const string AllName = "all";

    /// <summary>Claude Code alone: the default.</summary>
    public static readonly HarnessSelection ClaudeOnly = new(false, false);

    /// <summary>Every harness.</summary>
    public static readonly HarnessSelection All = new(true, true);

    /// <summary>The values <c>--harness</c> accepts, in the order they are listed to the user.</summary>
    public static readonly IReadOnlyList<string> ValidNames = [ClaudeName, CodexName, OpenCodeName, AllName];

    /// <summary>The project folders and root files that hold Codex's copies.</summary>
    public static readonly IReadOnlyList<string> CodexPaths = [".agents", ".codex"];

    /// <summary>The project folders and root files that hold OpenCode's copies.</summary>
    public static readonly IReadOnlyList<string> OpenCodePaths = [".opencode", "opencode.json"];

    /// <summary>
    /// The harnesses besides Claude Code that are on, as <c>harnesses.enabled</c> lists them: Codex
    /// before OpenCode.
    /// </summary>
    public IReadOnlyList<string> Enabled
    {
        get
        {
            var enabled = new List<string>();
            if (Codex)
                enabled.Add(CodexName);
            if (OpenCode)
                enabled.Add(OpenCodeName);
            return enabled;
        }
    }

    /// <summary>
    /// The top-level folders and root files of the harnesses that are off, which a generated project
    /// does not get.
    /// </summary>
    public IReadOnlyList<string> DisabledPaths
    {
        get
        {
            var paths = new List<string>();
            if (!Codex)
                paths.AddRange(CodexPaths);
            if (!OpenCode)
                paths.AddRange(OpenCodePaths);
            return paths;
        }
    }

    /// <summary>
    /// Whether <paramref name="relativePath"/> (relative to the project root, either separator) is
    /// one of <see cref="DisabledPaths"/> or lies under one of them.
    /// </summary>
    /// <param name="relativePath">A path relative to the project root.</param>
    public bool IsDisabledPath(string relativePath)
    {
        var first = relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return first is not null && DisabledPaths.Contains(first);
    }

    /// <summary>
    /// Reads the value of <c>--harness</c>: comma-separated <c>claude</c>, <c>codex</c>,
    /// <c>opencode</c> or <c>all</c>, in any case, with spaces around the names ignored. Claude Code
    /// is on whether or not it is named; an empty value is Claude Code alone.
    /// </summary>
    /// <param name="value">The option's value.</param>
    /// <returns>The harnesses the value names.</returns>
    /// <exception cref="UserFriendlyException">A name is not one of <see cref="ValidNames"/>.</exception>
    public static HarnessSelection Parse(string? value)
    {
        var codex = false;
        var openCode = false;
        foreach (var raw in (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case ClaudeName:
                    break;
                case CodexName:
                    codex = true;
                    break;
                case OpenCodeName:
                    openCode = true;
                    break;
                case AllName:
                    codex = openCode = true;
                    break;
                default:
                    throw new UserFriendlyException($"Unknown harness '{raw}'. Valid values: {string.Join(", ", ValidNames)} (comma-separated; claude is always included).");
            }
        }
        return new HarnessSelection(codex, openCode);
    }

    /// <summary>The selection as a <c>--harness</c> value, Claude Code first: <c>claude,codex</c>.</summary>
    public override string ToString() => string.Join(",", [ClaudeName, .. Enabled]);
}
