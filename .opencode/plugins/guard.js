// Runs scripts/guard.mjs before each tool call, as Claude Code and Codex do through their hooks, and
// gives each shell the GitHub account this clone chose. OpenCode loads it with no config entry.
import { spawnSync } from "node:child_process";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const ROOT = dirname(dirname(dirname(fileURLToPath(import.meta.url))));

const run = (script, input) => spawnSync("node", [join(ROOT, "scripts", script)], { cwd: ROOT, input, encoding: "utf8", windowsHide: true, timeout: 30_000 });

export default {
  id: "guard",
  setup: async (ctx) => {
    await ctx.tool.hook("execute.before", (event) => {
      const res = run("guard.mjs", JSON.stringify({ tool_name: event.tool, tool_input: event.input }));
      // A guard that could not run has not allowed anything.
      if (res.status !== 0) throw new Error(res.stderr?.trim() || "Blocked: scripts/guard.mjs could not run.");
    });

    // gh acts as the chosen account (git config agentic.githubAccount). Last, and never fatal.
    try {
      if (typeof ctx.shell?.hook !== "function") return;
      const { shellTokenHook } = await import("../../scripts/lib/agent-launch.mjs");
      await ctx.shell.hook("create.before", shellTokenHook(() => run("gh-token.mjs").stdout?.trim() || null));
    } catch {
      // gh stays on the globally active account.
    }
  },
};
