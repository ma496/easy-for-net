import { strict as assert } from "node:assert";
import { spawnSync } from "node:child_process";
import { cpSync, existsSync, mkdtempSync, readFileSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { MANIFEST } from "../lib/agents-sync.mjs";
import { toggleHarnesses } from "../lib/harness-toggle.mjs";
import { ENABLED_HARNESSES, HARNESSES, REPO_ROOT } from "../lib/project-config.mjs";

/**
 * A temporary copy of this checkout's agentic layer with every harness enabled and synced, for a
 * test to change. A generated project ships with Codex and OpenCode off, and its config writes
 * `harnesses.enabled` over several lines: the copy turns them on, so the same tests run in full
 * there. Here, where both are on, the copy is the committed files as they are.
 */
export function layerCopy(prefix) {
  const copy = mkdtempSync(join(tmpdir(), prefix));
  for (const entry of ["scripts", ".claude", ".agents", ".codex", ".opencode", "agentic.config.json", ".mcp.json", "opencode.json", MANIFEST]) {
    if (!existsSync(join(REPO_ROOT, entry))) continue;
    cpSync(join(REPO_ROOT, entry), join(copy, entry), { recursive: true, filter: (src) => !/node_modules/.test(src) });
  }
  const cfg = join(copy, "agentic.config.json");
  const off = toggleHarnesses(readFileSync(cfg, "utf8"), "disable", HARNESSES);
  writeFileSync(cfg, toggleHarnesses(off.text, "enable", HARNESSES).text);
  if (ENABLED_HARNESSES.length < HARNESSES.length) {
    const env = { ...process.env };
    delete env.AGENTIC_CONFIG;
    const sync = spawnSync("node", [join(copy, "scripts", "agents-sync.mjs")], { encoding: "utf8", env });
    assert.equal(sync.status, 0, sync.stderr);
  }
  return copy;
}
