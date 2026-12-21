/**
 * What a subagent may not do, whichever harness runs it.
 *
 * Claude Code narrows a subagent to the tools its `.claude/agents/<name>.md` lists. OpenCode's
 * copy carries the same limits as permission rules. Codex cannot narrow a subagent from its agent
 * file (its sandbox setting there is not honoured), so the limits are enforced here, from the
 * list `pnpm agents:sync` writes into `.agents-sync.json` at the repository root:
 *
 * - a read-only subagent (one listing no tool that edits) may not make a call that names a file
 *   to change: an edit or patch tool, a patch applied through the shell, or any other tool but a
 *   read or a search that names a path. A plain shell command is not judged here: a shell write
 *   (`sed -i`, a redirect) is beyond what a guard can read from command text;
 * - a subagent may call the `playwright` server's tools only as its agent file lists them, tool by
 *   tool, as Claude Code allows it.
 *
 * The main session is no subagent (`agent` is empty, or a primary agent's name), so neither
 * rule touches it.
 */
import { existsSync, readFileSync } from "node:fs";
import { join } from "node:path";

const strings = (v) => (Array.isArray(v) ? v.filter((x) => typeof x === "string") : []);

/** The subagent lists in the sync's manifest, or empty lists when there is none or it does not parse. */
export function loadAgentAccess(repoRoot) {
  const empty = { subagents: [], readOnly: [], playwright: {} };
  const file = join(repoRoot, ".agents-sync.json");
  if (!existsSync(file)) return empty;
  try {
    const agents = JSON.parse(readFileSync(file, "utf8"))?.agents ?? {};
    const playwright = {};
    if (agents.playwright && typeof agents.playwright === "object" && !Array.isArray(agents.playwright)) {
      for (const [name, tools] of Object.entries(agents.playwright)) playwright[name] = strings(tools);
    }
    return { subagents: strings(agents.subagents), readOnly: strings(agents.readOnly), playwright };
  } catch {
    return empty;
  }
}

/** A browser tool, as Claude Code and Codex (`mcp__playwright__…`) or OpenCode (`playwright_…`) name it. */
const BROWSER_TOOL = /^(?:mcp__playwright__|playwright_)/;

/** Why this call is outside what its subagent may do, or null. */
export function agentRefusal(call, access) {
  const agent = call?.agent;
  if (!agent) return null;
  // The path guard's own test of a call that may write: anything but a read or a search, naming a file.
  const edits = call.kind === "edit" || (call.kind !== "read" && call.kind !== "search" && call.paths.length > 0);
  if (edits && access.readOnly.includes(agent)) {
    const what = call.paths.length > 0 ? `'${call.paths[0]}'` : "a file";
    return (
      `Blocked: the ${agent} subagent is read-only (.claude/agents/${agent}.md lists no tool that edits), ` +
      `so it may not change ${what}. Report the change in its verdict; the agent that owns the area makes it.`
    );
  }
  if (BROWSER_TOOL.test(call.tool) && access.subagents.includes(agent)) {
    const tool = call.tool.replace(BROWSER_TOOL, "");
    const allowed = Object.hasOwn(access.playwright, agent) ? access.playwright[agent] : [];
    if (!allowed.includes(tool)) {
      return allowed.length === 0
        ? `Blocked: the ${agent} subagent does not list the browser's tools (.claude/agents/${agent}.md), ` +
            `so it may not call ${call.tool}. The UI and QA reviewers are the ones that open the app.`
        : `Blocked: the ${agent} subagent's agent file (.claude/agents/${agent}.md) does not list ${tool}, ` +
            "so it may not call it; it has the browser tools it lists, and no others.";
    }
  }
  return null;
}
