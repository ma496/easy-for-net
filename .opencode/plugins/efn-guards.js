// Runs this repository's guards (.claude/hooks) in OpenCode: hand-written, not generated.
//
// OpenCode (2.x) loads every plugin in .opencode/plugins with no config entry. Before each tool
// call this one asks lib/opencode-route.mjs which guards judge it, runs each as a child process
// with the call on stdin, exactly as Claude Code and Codex run them, and refuses the call when a
// guard exits 2 (its stderr is the reason the model sees). A guard that cannot run refuses the
// call too. After an edit it runs the conventions hook, and it adds the session-start text to
// each session's context. The static `permissions` in opencode.json deny the secret files and
// build output as a second layer, in case a release stops calling this hook.
import { spawnSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { afterEditHooks, routeToolCall } from "../../.claude/hooks/lib/opencode-route.mjs";

const ROOT = dirname(dirname(dirname(fileURLToPath(import.meta.url))));
const HOOKS = join(ROOT, ".claude", "hooks");

function deniedMcpTools() {
  try {
    return JSON.parse(readFileSync(join(ROOT, "agentic.config.json"), "utf8")).hooks?.deniedMcpTools ?? {};
  } catch {
    // Unread, nothing is known to be denied: MCP calls are refused until it reads again.
    return null;
  }
}

/** Runs one hook with the call on stdin: `{ status, stderr, stdout }`, status null when it could not start. */
function runHook(file, payload) {
  // A guard answers in well under a second; one that hangs is stopped and counts as not answering.
  const res = spawnSync("node", [join(HOOKS, file)], { cwd: ROOT, input: JSON.stringify(payload), encoding: "utf8", windowsHide: true, timeout: 30_000 });
  return { status: res.error ? null : res.status, stderr: (res.stderr ?? "").trim(), stdout: (res.stdout ?? "").trim(), error: res.error };
}

export default {
  id: "efn-guards",
  setup: async (ctx) => {
    const cwd = ctx.location?.directory || ROOT;
    const denied = deniedMcpTools();

    await ctx.tool.hook("execute.before", (event) => {
      const { payload, guards, refusal } = routeToolCall(event, { cwd, deniedMcpTools: denied });
      if (refusal) throw new Error(refusal);
      for (const guard of guards) {
        const res = runHook(guard, payload);
        if (res.status === 0) continue;
        if (res.status === 2) throw new Error(res.stderr || `Blocked by ${guard}.`);
        // Fail closed: a guard that did not answer has not allowed anything.
        throw new Error(`Blocked: the guard ${guard} could not run (${res.error?.message ?? `exit ${res.status}`}${res.stderr ? `: ${res.stderr}` : ""}).`);
      }
    });

    await ctx.tool.hook("execute.after", (event) => {
      const { payload, hooks } = afterEditHooks(event, { cwd });
      for (const hook of hooks) {
        const res = runHook(hook, payload);
        // The edit is made; this tells the model what in it breaks a convention, as Claude Code's
        // PostToolUse hook does.
        if (res.status === 2 && res.stderr) throw new Error(`The edit was made, but: ${res.stderr}`);
      }
    });

    const started = new Map();
    await ctx.session.hook(
      "context",
      (event) => {
        if (!started.has(event.sessionID)) started.set(event.sessionID, runHook("session-start.mjs", {}).stdout);
        const text = started.get(event.sessionID);
        if (text && Array.isArray(event.system)) event.system.push({ type: "text", text });
      },
      {},
    );
  },
};
