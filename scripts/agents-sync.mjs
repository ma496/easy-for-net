#!/usr/bin/env node
/**
 * `pnpm agents:sync`: write the Codex and OpenCode copies of the agentic layer from `.claude/`.
 * `pnpm agents:sync --check`: write nothing; exit 1 when any copy differs from what `.claude/`
 * produces (a source edited without a sync, or a copy edited by hand). The gate runs `--check`.
 *
 * The mapping is `lib/agents-sync.mjs`. This file only reads the sources and touches the disk:
 * it writes and removes the files the manifest says it owns, and refuses to overwrite one it did
 * not write. It writes through the filesystem, not an agent's edit tool, so the path guard that
 * refuses a hand edit of a generated file does not stop it.
 */
import { existsSync, mkdirSync, readdirSync, readFileSync, rmdirSync, rmSync, statSync, writeFileSync } from "node:fs";
import { dirname, join, relative } from "node:path";
import { diffAgainstDisk, MANIFEST, plan } from "./lib/agents-sync.mjs";
import { assertValidConfig, config, REPO_ROOT } from "./lib/project-config.mjs";
import { scriptArgs } from "./lib/proc.mjs";

assertValidConfig(config);
const CHECK = scriptArgs().includes("--check");
const root = REPO_ROOT;
const at = (p) => join(root, ...p.split("/"));

/** Every file under a directory, as forward-slash paths relative to it. */
function filesUnder(dir) {
  const out = [];
  const walk = (d) => {
    for (const entry of readdirSync(d, { withFileTypes: true }).sort((a, b) => a.name.localeCompare(b.name))) {
      const full = join(d, entry.name);
      if (entry.isDirectory()) walk(full);
      else if (entry.isFile()) out.push(relative(dir, full).split("\\").join("/"));
    }
  };
  if (existsSync(dir)) walk(dir);
  return out;
}

/** `name.md` files in a directory, by name. */
function markdownIn(dir) {
  const out = new Map();
  if (!existsSync(dir)) return out;
  for (const f of readdirSync(dir).sort()) {
    if (f.endsWith(".md") && statSync(join(dir, f)).isFile()) out.set(f.slice(0, -3), readFileSync(join(dir, f), "utf8"));
  }
  return out;
}

const skills = new Map();
const skillsDir = at(".claude/skills");
if (existsSync(skillsDir)) {
  for (const entry of readdirSync(skillsDir, { withFileTypes: true }).sort((a, b) => a.name.localeCompare(b.name))) {
    if (!entry.isDirectory()) continue;
    const dir = join(skillsDir, entry.name);
    skills.set(entry.name, new Map(filesUnder(dir).map((rel) => [rel, readFileSync(join(dir, ...rel.split("/")))])));
  }
}

let mcpJson = {};
if (existsSync(at(".mcp.json"))) {
  try {
    mcpJson = JSON.parse(readFileSync(at(".mcp.json"), "utf8"));
  } catch (err) {
    console.error(`agents:sync: .mcp.json does not parse (${err.message}).`);
    process.exit(1);
  }
}
const SETTINGS = ".claude/settings.json";
const settingsText = existsSync(at(SETTINGS)) ? readFileSync(at(SETTINGS), "utf8") : null;

const { files, problems, settings, skipped } = plan({
  skills,
  agents: markdownIn(at(".claude/agents")),
  commands: markdownIn(at(".claude/commands")),
  mcpJson,
  settingsText,
  deniedMcpTools: config.hooks?.deniedMcpTools ?? {},
  projectDocMaxBytes: config.harnesses?.codex?.projectDocMaxBytes ?? 131072,
});
if (problems.length > 0) {
  for (const p of problems) console.error(`agents:sync: ${p}`);
  process.exit(1);
}

let previous = [];
if (existsSync(at(MANIFEST))) {
  try {
    const files = JSON.parse(readFileSync(at(MANIFEST), "utf8")).files;
    previous = Array.isArray(files) ? files.filter((f) => typeof f === "string") : [];
  } catch {
    console.error(`agents:sync: ${MANIFEST} does not parse; treating every existing file as not the sync's own.`);
  }
}

const read = (p) => (existsSync(at(p)) && statSync(at(p)).isFile() ? readFileSync(at(p)) : null);
const { write, remove, foreign } = diffAgainstDisk(files, previous, read);

if (foreign.length > 0) {
  console.error("agents:sync: these files are in the way and were not written by the sync, so it will not overwrite them:");
  for (const p of foreign) console.error(`  ${p}`);
  console.error("Move them aside (or delete them if they are stale copies), then run pnpm agents:sync again.");
  process.exit(1);
}

// `.claude/settings.json` is hand-written but for its denied MCP tools, which the sync owns.
const settingsStale = settings !== null && settings !== settingsText;

if (CHECK) {
  if (write.length === 0 && remove.length === 0 && !settingsStale) {
    console.log(`agents:sync --check: the ${files.size} generated files match .claude/.`);
    process.exit(0);
  }
  console.error("agents:sync --check: the generated harness files do not match .claude/.");
  for (const p of write) console.error(`  ${read(p) === null ? "missing" : "differs"}  ${p}`);
  for (const p of remove) console.error(`  stale    ${p}`);
  if (settingsStale) console.error(`  differs  ${SETTINGS} (its permissions.deny MCP entries, from hooks.deniedMcpTools, or its layout: the sync writes it as two-space JSON)`);
  console.error("Edit the source under .claude/ (never the copy), then run pnpm agents:sync and commit the result.");
  process.exit(1);
}

if (settingsStale) writeFileSync(at(SETTINGS), settings);
for (const p of write) {
  mkdirSync(dirname(at(p)), { recursive: true });
  writeFileSync(at(p), files.get(p));
}
for (const p of remove) {
  rmSync(at(p), { force: true });
  // Drop directories the removal left empty, below the top-level folder (`.agents`, `.codex`, `.opencode`).
  const top = at(p.split("/")[0]);
  let dir = dirname(at(p));
  while (dir.startsWith(top) && dir !== top && existsSync(dir) && readdirSync(dir).length === 0) {
    rmdirSync(dir);
    dir = dirname(dir);
  }
}
const changed = write.length + remove.length + (settingsStale ? 1 : 0);
console.log(
  changed === 0
    ? `agents:sync: the ${files.size} generated files already match .claude/.`
    : `agents:sync: wrote ${write.length}${settingsStale ? ` and ${SETTINGS}` : ""}, removed ${remove.length} (of ${files.size} generated files).`,
);
if (skipped.length > 0) {
  const by = (h) => skipped.filter((s) => s.harness === h).length;
  console.log(
    `${skipped.length} permission entries are left to the guards, since no rule of that harness can express them ` +
      `(Codex ${by("codex")}, OpenCode ${by("opencode")}); .codex/rules/project.rules lists Codex's.`,
  );
  for (const s of skipped.filter((x) => x.harness === "opencode")) console.log(`  opencode ${s.source} — ${s.why}`);
}
