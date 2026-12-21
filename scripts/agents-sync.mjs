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
import { existsSync, mkdirSync, readdirSync, readFileSync, realpathSync, rmdirSync, rmSync, statSync, writeFileSync } from "node:fs";
import { dirname, join, posix, relative, sep } from "node:path";
import { diffAgainstDisk, HARNESS_FILES, harnessFileSource, harnessOf, LEGACY_MANIFEST, MANIFEST, MIRROR_ROOTS, overlayMirrors, plan } from "./lib/agents-sync.mjs";
import { APPS, assertValidConfig, config, ENABLED_HARNESSES, REPO_ROOT } from "./lib/project-config.mjs";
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

/** The skills, agents and commands of a `.claude` folder. */
function readSources(claudeDir) {
  const skills = new Map();
  const skillsDir = join(claudeDir, "skills");
  if (existsSync(skillsDir)) {
    for (const entry of readdirSync(skillsDir, { withFileTypes: true }).sort((a, b) => a.name.localeCompare(b.name))) {
      if (!entry.isDirectory()) continue;
      const dir = join(skillsDir, entry.name);
      skills.set(entry.name, new Map(filesUnder(dir).map((rel) => [rel, readFileSync(join(dir, ...rel.split("/")))])));
    }
  }
  return { skills, agents: markdownIn(join(claudeDir, "agents")), commands: markdownIn(join(claudeDir, "commands")) };
}
const sources = readSources(at(".claude"));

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

// The hand-written harness files (.codex/hooks.json, the OpenCode plugin) are copied from their
// sources under scripts/agents/harness-files/, byte for byte.
const harnessFiles = new Map();
const missingSources = [];
for (const target of HARNESS_FILES) {
  if (!ENABLED_HARNESSES.includes(harnessOf(target))) continue;
  const source = harnessFileSource(target);
  if (existsSync(at(source))) harnessFiles.set(target, readFileSync(at(source)));
  else missingSources.push(`${source} is missing; it is the source of ${target}.`);
}

const rest = {
  harnesses: ENABLED_HARNESSES,
  harnessFiles,
  mcpJson,
  settingsText,
  deniedMcpTools: config.hooks?.deniedMcpTools ?? {},
  projectDocMaxBytes: config.harnesses?.codex?.projectDocMaxBytes ?? 131072,
};
const { files, problems, settings, skipped } = plan({ ...sources, ...rest });
problems.push(...missingSources);

/** Whether a forward-slash path is relative, never climbs, and (where it exists) resolves inside the repository. */
function insideRepo(p) {
  if (posix.isAbsolute(p) || /^[A-Za-z]:/.test(p) || p.split("/").some((s) => s === "..")) return false;
  let existing = at(p);
  while (!existsSync(existing)) existing = dirname(existing);
  const real = realpathSync(existing);
  const rootReal = realpathSync(root);
  return real === rootReal || real.startsWith(rootReal + sep);
}

// A template's overlay (`<app>/../overlay/`, beside its backend and web folders) replaces some
// .claude files in the projects generated from it. The generator copies committed mirrors, so the
// overlay carries the mirrors of what it replaces; they are written and checked here like the root's.
const overlays = [];
for (const app of APPS) {
  const overlay = posix.join(posix.dirname(String(app.backend ?? "")), "overlay");
  if (!app.backend || overlays.some((o) => o.dir === overlay)) continue;
  // The sync writes and removes files there, so the overlay must lie inside this repository: an app
  // path that climbs out of it (or a symlink that leads out, at the overlay or at one of its copy
  // folders) is refused, never followed.
  if (![overlay, ...MIRROR_ROOTS.map((r) => `${overlay}/${r}`)].every(insideRepo)) {
    problems.push(`${app.name ?? app.backend}: its overlay ${overlay} is not inside the repository, so the sync will not write there; give apps[].backend a path inside it`);
    continue;
  }
  // an overlay with mirrors but no .claude left is still visited, so its copies are removed
  if (![".claude/", ...MIRROR_ROOTS].some((r) => existsSync(at(`${overlay}/${r}`)))) continue;
  const mirrors = overlayMirrors(sources, readSources(at(`${overlay}/.claude`)), rest);
  for (const p of mirrors.problems) problems.push(`${overlay}: ${p}`);
  for (const [p, c] of mirrors.files) files.set(`${overlay}/${p}`, c);
  overlays.push({ dir: overlay });
}
if (problems.length > 0) {
  for (const p of problems) console.error(`agents:sync: ${p}`);
  process.exit(1);
}

// The manifest moved from .agents/agents-sync.json to the root: where only the old one exists, it is
// what the last sync wrote, and it is removed once the new one is in place.
const legacyManifest = existsSync(at(LEGACY_MANIFEST));
const manifestPath = existsSync(at(MANIFEST)) ? MANIFEST : legacyManifest ? LEGACY_MANIFEST : null;
let previous = [];
if (manifestPath) {
  try {
    const files = JSON.parse(readFileSync(at(manifestPath), "utf8")).files;
    previous = Array.isArray(files) ? files.filter((f) => typeof f === "string") : [];
  } catch {
    console.error(`agents:sync: ${manifestPath} does not parse; treating every existing file as not the sync's own.`);
  }
}

// Everything in an overlay's mirror folders is the sync's own (nobody writes there by hand, and the
// root manifest does not list it), so it is overwritten freely and a copy no longer needed is removed.
const overlayOwned = overlays.flatMap(({ dir }) => MIRROR_ROOTS.flatMap((root) => filesUnder(at(`${dir}/${root}`)).map((rel) => `${dir}/${root}${rel}`)));
const read = (p) => (existsSync(at(p)) && statSync(at(p)).isFile() ? readFileSync(at(p)) : null);
const { write, remove, foreign } = diffAgainstDisk(files, [...previous, ...overlayOwned], read);
for (const p of overlayOwned) if (!files.has(p)) remove.push(p);
if (legacyManifest) remove.push(LEGACY_MANIFEST);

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
  // Drop directories the removal left empty, up to and including the top-level folder (`.agents`,
  // `.codex`, `.opencode`, or the same folder in an overlay), so a harness turned off leaves no
  // empty folder behind. A folder holding anything else stays.
  const overlay = overlays.find((o) => p.startsWith(`${o.dir}/`));
  const inside = overlay ? p.slice(overlay.dir.length + 1) : p;
  if (!inside.includes("/")) continue;
  const top = at(overlay ? `${overlay.dir}/${inside.split("/")[0]}` : inside.split("/")[0]);
  let dir = dirname(at(p));
  while ((dir === top || dir.startsWith(top + sep)) && existsSync(dir) && readdirSync(dir).length === 0) {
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
