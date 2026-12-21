/**
 * Which guards judge an OpenCode tool call, and what they are sent.
 *
 * OpenCode has no hook that runs a command: its project plugin (.opencode/plugins/efn-guards.js)
 * sees each tool call in `ctx.tool.hook("execute.before")` and runs the guards itself. This module
 * is the decision that plugin makes, with no OpenCode dependency, so `hook-tests.mjs` can run
 * every case through it.
 *
 * - `shell`: the shell guard, then the path guard (a patch run through the shell names its files
 *   in the command; a read-only subagent's file-naming call is refused there too).
 * - `edit` / `write` / `patch`: the path guard.
 * - `read` / `grep` / `glob`: the secret-read guard (and the path guard, for a subagent's access).
 * - a tool named in `hooks.deniedMcpTools` (`<server>_<tool>`): refused outright, whatever it carries;
 *   any other MCP tool: the path guard, which holds
 *   a subagent to the browser tools its agent file lists.
 * - anything else (`skill`, `subagent`, `webfetch`, …): no guard.
 */
import { normalizeToolCall } from "./harness-input.mjs";

const BY_KIND = {
  shell: ["guard-bash.mjs", "guard-protected-paths.mjs"],
  edit: ["guard-protected-paths.mjs"],
  read: ["guard-secret-reads.mjs", "guard-protected-paths.mjs"],
  search: ["guard-secret-reads.mjs", "guard-protected-paths.mjs"],
  mcp: ["guard-protected-paths.mjs"],
  other: [],
};

/**
 * @param {{ tool?: string, agent?: string, input?: object }} event  OpenCode's `execute.before` event
 * @param {{ cwd?: string, deniedMcpTools?: Record<string, string[]> }} [context]
 * @returns {{ payload: object, guards: string[], refusal: string | null, kind: string }}
 *   payload: what each guard reads on stdin; guards: the guard files to run, in order; refusal:
 *   the message to refuse with before any guard runs, else null.
 */
/** OpenCode's own tools; any other name is an MCP server's. */
const BUILT_IN = new Set([
  "shell", "edit", "write", "patch", "read", "list", "grep", "glob", "webfetch", "websearch",
  "question", "skill", "subagent", "execute", "generate_image", "todowrite", "todoread",
]);

export function routeToolCall(event, { cwd = "", deniedMcpTools = {} } = {}) {
  const payload = { harness: "opencode", tool: String(event?.tool ?? ""), agent: String(event?.agent ?? ""), input: event?.input ?? {}, cwd };
  const call = normalizeToolCall(payload);
  const kind = call?.kind ?? "other";
  let refusal = null;
  // `deniedMcpTools: null` means the config could not be read: nothing is known to be allowed, so
  // every MCP server's tool is refused, whatever it carries.
  if (deniedMcpTools === null && payload.tool && !BUILT_IN.has(payload.tool)) {
    refusal = `Blocked: ${payload.tool} is an MCP tool, and agentic.config.json could not be read to say whether it is denied (hooks.deniedMcpTools).`;
  }
  // By name, whatever the input carries: `redis_json_set` takes a `path`, which would read as an edit.
  {
    for (const [server, tools] of Object.entries(deniedMcpTools ?? {})) {
      if (tools.some((t) => `${server}_${t}` === payload.tool)) {
        refusal =
          `Blocked: ${payload.tool} writes to the ${server} server, and no agent may call it ` +
          "(hooks.deniedMcpTools in agentic.config.json). Read with the server's read tools, or ask the user.";
      }
    }
  }
  return { payload, guards: BY_KIND[kind] ?? [], refusal, kind };
}

/** What the plugin does after an edit: the conventions hook, fed the same payload. */
export function afterEditHooks(event, { cwd = "" } = {}) {
  const { payload, kind } = routeToolCall(event, { cwd });
  return kind === "edit" ? { payload, hooks: ["project-conventions.mjs"] } : { payload, hooks: [] };
}
