/**
 * One tool call, whichever agent harness made it.
 *
 * The guards were written against Claude Code's hook payload. Codex sends the same shape for a
 * shell command but carries an edit as a whole patch, and OpenCode's plugin hands over its own
 * event. This module turns each into one record, so every guard keeps a single set of rules and
 * reads the parts it judges from here:
 *
 *   { harness, kind, tool, command, paths, glob, agent, cwd }
 *
 * - `harness`: "claude" | "codex" | "opencode".
 * - `kind`: "shell" | "edit" | "read" | "search" | "mcp" | "other".
 * - `command`: the shell command for a shell call, else "".
 * - `paths`: every file the call names (an edit's target, a patch's files, a read's file, a
 *   search's path). A relative one (a patch's always are, OpenCode's often) is resolved against
 *   `cwd` when the payload names one, so a rule written against the full path (`/src/...`, as
 *   Claude Code gives it) sees the same path whichever harness made the call.
 * - `glob`: a search's file filter (Claude's Grep `glob`, OpenCode's grep `include`), else "".
 * - `agent`: the subagent making the call (Codex `agent_type`, OpenCode `agent`), else "".
 * - `cwd`: the working directory the call ran in. OpenCode's `execute.before` event carries none,
 *   so its plugin adds the session's directory before forwarding the event.
 *
 * The payload shapes are the ones recorded in specs/multi-harness.md ("Harness formats").
 * Input that is not a tool call normalises to null, which every guard treats as "allow", as
 * it always has: a guard that refused everything it could not parse would stop all work. A
 * tool call it does not recognise is the opposite case: it is judged by what it carries (a
 * `command`, a `path`, a patch), never waved through because its name is new.
 */
import nodePath, { win32 } from "node:path";

/** The whole of stdin, as text. */
export function readStdin() {
  return new Promise((resolve) => {
    let buf = "";
    process.stdin.setEncoding("utf8");
    process.stdin.on("data", (chunk) => (buf += chunk));
    process.stdin.on("end", () => resolve(buf));
  });
}

/** Every file a Codex/OpenCode patch adds, updates, deletes or moves to. */
export function patchPaths(patch) {
  const paths = [];
  for (const line of String(patch ?? "").split(/\r?\n/)) {
    // Leading whitespace is tolerated: a parser that trims its header lines would still apply them.
    const m = line.match(/^\s*\*\*\*\s*(?:Add File|Update File|Delete File|Move to)\s*:\s*(.+?)\s*$/);
    if (m && !paths.includes(m[1])) paths.push(m[1]);
  }
  return paths;
}

const strings = (...values) => values.filter((v) => typeof v === "string" && v.length > 0);

/**
 * A path as the rules should see it: resolved against `cwd` when it is relative and `cwd` is known.
 * What it joins has forward slashes on every platform, as the rules are written; Windows opens
 * such a path too. `path` is the platform's own `node:path`, passed in by the tests alone.
 */
export const resolvePath = (cwd, p, path = nodePath) =>
  !cwd || path.isAbsolute(p) || win32.isAbsolute(p) ? p : path.join(cwd, p).split(path.sep).join("/");
const resolved = (cwd) => (p) => resolvePath(cwd, p);

/** A shell command that runs Codex's `apply_patch` carries the patch inline; its files are named in it. */
const shellPatchPaths = (command) => (/\bapply_patch\b/.test(command) ? patchPaths(command) : []);

/** Claude Code's tool names, by what the guards judge them as. */
const CLAUDE_KIND = {
  Bash: "shell",
  PowerShell: "shell",
  Edit: "edit",
  MultiEdit: "edit",
  Write: "edit",
  NotebookEdit: "edit",
  Read: "read",
  Grep: "search",
  Glob: "search",
};

/** OpenCode's built-in tool names, by kind. Any other name is an MCP tool (`<server>_<tool>`). */
const OPENCODE_KIND = {
  shell: "shell",
  edit: "edit",
  write: "edit",
  patch: "edit",
  read: "read",
  list: "read",
  grep: "search",
  glob: "search",
};
// `generate_image` writes the file its `path` names, so it is left to be judged by what it carries.
const OPENCODE_OTHER = new Set(["webfetch", "websearch", "question", "skill", "subagent", "execute"]);

function fromOpenCode(event) {
  const tool = String(event.tool ?? "");
  const input = event.input && typeof event.input === "object" ? event.input : {};
  const sessionDir = String(event.cwd ?? "");
  // A shell command runs in its `workdir` when it names one, which is where its branch is.
  const cwd = typeof input.workdir === "string" && input.workdir && typeof input.command === "string" ? resolved(sessionDir)(input.workdir) : sessionDir;
  const command = typeof input.command === "string" ? input.command : "";
  const named = [...patchPaths(input.patchText), ...strings(input.path, input.filePath, input.file_path)];
  // A name this table does not know (a renamed tool, an alias, an MCP tool) is judged by what it
  // carries: a command as a shell call, a file as an edit. Only a call carrying neither is "mcp".
  const kind =
    OPENCODE_KIND[tool] ??
    (OPENCODE_OTHER.has(tool) || !tool ? "other" : command ? "shell" : named.length > 0 ? "edit" : "mcp");
  return {
    harness: "opencode",
    kind,
    tool,
    command: kind === "shell" ? command : "",
    paths: [...named, ...(kind === "shell" ? shellPatchPaths(command) : [])].map(resolved(cwd)),
    glob: kind === "search" ? (strings(input.include)[0] ?? "") : "",
    agent: String(event.agent ?? ""),
    cwd,
  };
}

function fromHookPayload(payload) {
  const tool = String(payload.tool_name ?? "");
  const input = payload.tool_input && typeof payload.tool_input === "object" ? payload.tool_input : {};
  // Codex adds a turn id to every tool event; Claude Code does not.
  const harness = "turn_id" in payload || tool === "apply_patch" ? "codex" : "claude";
  const cwd = String(payload.cwd ?? "");
  const agent = String(payload.agent_type ?? "");

  if (tool === "apply_patch") {
    // Codex carries the whole patch in `command`. It is not a shell command, so it is never
    // handed to the shell guard; its files go to the path guard.
    return { harness, kind: "edit", tool, command: "", paths: patchPaths(input.command).map(resolved(cwd)), glob: "", agent, cwd };
  }

  // A payload with no tool name is judged by what it carries, as the guards always did.
  const command = typeof input.command === "string" ? input.command : "";
  const kind = tool.startsWith("mcp__") ? "mcp" : (CLAUDE_KIND[tool] ?? (tool ? "other" : command ? "shell" : "edit"));
  return {
    harness,
    kind,
    tool,
    // Any `command` is handed on, whatever the tool: the shell guard has always judged one
    // wherever it appeared, and a tool it does not know is no reason to stop.
    command,
    paths: [...strings(input.file_path, input.notebook_path, input.path), ...shellPatchPaths(command)].map(resolved(cwd)),
    glob: tool === "Grep" ? (strings(input.glob)[0] ?? "") : "",
    agent,
    cwd,
  };
}

/**
 * The tool call a raw hook input describes, or null when it describes none.
 *
 * @param {string|object} raw  stdin text, or the parsed object
 */
export function normalizeToolCall(raw) {
  let payload = raw;
  if (typeof raw === "string") {
    try {
      payload = JSON.parse(raw);
    } catch {
      return null;
    }
  }
  if (!payload || typeof payload !== "object" || Array.isArray(payload)) return null;
  // OpenCode's plugin (.opencode/plugins) forwards its `execute.before` event under this marker.
  if (payload.harness === "opencode") return fromOpenCode(payload);
  if (!("tool_input" in payload) && !("tool_name" in payload)) return null;
  return fromHookPayload(payload);
}
