#!/usr/bin/env node
/**
 * `pnpm agents:enable <codex|opencode> [...]` and `pnpm agents:disable <codex|opencode> [...]`:
 * turn another agent harness on or off for this project. Changes only `harnesses.enabled` in
 * agentic.config.json (`lib/harness-toggle.mjs`), then runs `pnpm agents:sync`, which writes the
 * harness's copies of `.claude/` or removes them. Claude Code is always on.
 */
import { readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { checkHarnessNames, toggleHarnesses } from "./lib/harness-toggle.mjs";
import { runSync, scriptArgs } from "./lib/proc.mjs";
import { CONFIG_PATH, REPO_ROOT } from "./lib/project-config.mjs";

const [action, ...rest] = scriptArgs();
// `pnpm agents:enable -- codex` (the npm habit) hands the separator through after the action.
const requested = rest.filter((a) => a !== "--");
if (action !== "enable" && action !== "disable") {
  console.error("Usage: pnpm agents:enable <codex|opencode> [...], or pnpm agents:disable <codex|opencode> [...]");
  process.exit(1);
}
const checked = checkHarnessNames(requested);
if ("error" in checked) {
  console.error(`agents:${action}: ${checked.error}`);
  process.exit(1);
}

const result = toggleHarnesses(readFileSync(CONFIG_PATH, "utf8"), action, checked.names);
if ("error" in result) {
  console.error(`agents:${action}: ${result.error}`);
  process.exit(1);
}
for (const name of result.unchanged) console.log(`agents:${action}: ${name} is already ${action === "enable" ? "on" : "off"}.`);
if (result.changed.length === 0) process.exit(0);

writeFileSync(CONFIG_PATH, result.text);
console.log(`agents:${action}: harnesses.enabled is now [${result.enabled.join(", ")}] (Claude Code is always on).`);

const sync = runSync(process.execPath, [join(REPO_ROOT, "scripts", "agents-sync.mjs")], { stdio: "inherit", cwd: REPO_ROOT });
if (sync.status !== 0) {
  console.error(`agents:${action}: pnpm agents:sync failed; agentic.config.json is already changed. Fix what it reports, then run pnpm agents:sync.`);
  process.exit(1);
}
console.log(`Commit agentic.config.json with what the sync ${action === "enable" ? "wrote" : "removed"} (git status lists it).`);
