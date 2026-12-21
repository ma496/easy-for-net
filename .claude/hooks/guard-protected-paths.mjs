#!/usr/bin/env node
/**
 * PreToolUse guard: refuse edits to secrets, build output and the paths `hooks.protectedPaths`
 * names, and what a subagent may not do (lib/agent-access.mjs).
 *
 * The harness pipes the tool call as JSON on stdin (lib/harness-input.mjs reads Claude Code's,
 * Codex's and OpenCode's shapes). A Codex or OpenCode patch can name several files; the call
 * is refused when any one of them is. Exit 2 blocks the call and sends stderr back to the
 * model as feedback; exit 0 allows it.
 *
 * Paths are normalised to forward slashes before any rule sees them: on Windows the tool
 * hands over `D:\repo\.env`, and a rule written against `/.env` would otherwise wave it
 * straight through.
 */
import { config, REPO_ROOT } from "../../scripts/lib/project-config.mjs";
import { agentRefusal, loadAgentAccess } from "./lib/agent-access.mjs";
import { normalizeToolCall, readStdin } from "./lib/harness-input.mjs";
import { secretRuleFor } from "./secret-paths.mjs";

/** Generated output: editing it is lost on the next build, and hides the real fix. */
const BUILD_OUTPUT = /(^|\/)(dist|build|\.output|\.next|node_modules|coverage|bin|obj)\//;

/**
 * `hooks.protectedPaths`: each entry a regular expression, or `{ pattern, message }` whose message
 * says what to do instead (generated files name their source). An entry that does not compile
 * is skipped, as validateConfig already reports it.
 */
export function protectedRules(entries = config.hooks.protectedPaths) {
  const rules = [];
  for (const entry of Array.isArray(entries) ? entries : []) {
    const pattern = typeof entry === "string" ? entry : entry?.pattern;
    if (typeof pattern !== "string") continue;
    try {
      rules.push({ re: new RegExp(pattern), message: typeof entry?.message === "string" ? entry.message : null });
    } catch {
      // reported by validateConfig
    }
  }
  return rules;
}

/** The rule a path breaks, as the message to send back, or null when it may be written. */
export function refusalFor(rawPath, extraRules = protectedRules()) {
  const path = String(rawPath ?? "").replace(/\\/g, "/");
  if (!path) return null;

  // Files holding live credentials; their shared templates stay editable.
  const secret = secretRuleFor(path);
  if (secret) {
    return `Blocked: '${rawPath}' ${secret.what}. Put new settings in the shared template, and ask the user to copy any real value across themselves.`;
  }
  if (BUILD_OUTPUT.test(path)) {
    return `Blocked: '${rawPath}' is generated build output. Edit the source it is built from and rebuild.`;
  }
  // Anything else this project protects, from `hooks.protectedPaths` in agentic.config.json.
  const hit = extraRules.find((rule) => rule.re.test(path));
  if (hit?.message) return `Blocked: '${rawPath}' ${hit.message}`;
  if (hit) {
    return (
      `Blocked: '${rawPath}' matches a protected path in agentic.config.json (${hit.re.source}). ` +
      "If this file really must change, say why and let the user decide."
    );
  }
  return null;
}

const refuse = (message) => {
  process.stderr.write(`${message}\n`);
  process.exit(2);
};

const call = normalizeToolCall(await readStdin());
if (call) {
  const byAgent = agentRefusal(call, loadAgentAccess(REPO_ROOT));
  if (byAgent) refuse(byAgent);
  // Reading a file changes nothing: only a call that may write is held to the path rules.
  if (call.kind !== "read" && call.kind !== "search") {
    for (const target of call.paths) {
      const refusal = refusalFor(target);
      if (refusal) refuse(refusal);
    }
  }
}
process.exit(0);
