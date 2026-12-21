/**
 * What `pnpm agents:sync` writes: the Codex and OpenCode copies of the agentic layer, computed
 * from `.claude/` alone. Pure — every function takes the sources' text and returns the files'
 * text, so the mapping is tested with no harness installed (scripts/tests/agents-sync.test.mjs).
 *
 * `.claude/` is the one place a person edits. From it:
 *
 *   .claude/skills/<s>/**        → .agents/skills/<s>/**            byte for byte (Codex; OpenCode reads .claude/skills itself)
 *   .claude/agents/<a>.md        → .codex/agents/<a>.toml           name, description, developer_instructions
 *                                → .opencode/agents/<a>.md          description, mode: subagent, permissions
 *   .claude/commands/<c>.md      → .opencode/commands/<c>.md        description, the same body
 *                                → .agents/skills/<c>/SKILL.md      a Codex skill, run as `$<c> <arguments>`
 *
 * Their configuration comes from `lib/harness-config.mjs`: `.codex/config.toml`,
 * `.codex/rules/project.rules`, `opencode.json` (MCP servers and permissions), and the MCP entries
 * of `.claude/settings.json`'s `permissions.deny` (the one generated block of a hand-written file).
 *
 * Two files of each harness are written by hand, not translated: `scripts/agents/harness-files/`
 * holds them (`codex/hooks.json`, `opencode/plugins/efn-guards.js`), and the sync copies each byte
 * for byte to the same path under the repository root.
 *
 * And `.agents-sync.json` at the root, the manifest: every file the sync wrote (so it removes only
 * its own), the subagents that may not edit and the browser tools each one may call (the path guard reads it, since
 * Codex cannot narrow a subagent's sandbox from its agent file), and the command-skill ids
 * OpenCode must hide (its config denies them, so `/command` stays the one way in there).
 *
 * Each harness's files are written only while it is enabled (`harnesses.enabled` in
 * agentic.config.json): with neither, the sync writes the manifest and Claude's settings alone.
 *
 * No model is written: each harness's subagents run on its own default.
 */

import {
  claudeSettingsText,
  generatedNote,
  mcpServers,
  toCodexConfig,
  toCodexRules,
  toOpenCodeConfig,
  translatePermissions,
} from "./harness-config.mjs";

export { generatedNote };

export const MANIFEST = ".agents-sync.json";

/** Where the manifest lived before it moved to the root: read once as the previous manifest, then removed. */
export const LEGACY_MANIFEST = ".agents/agents-sync.json";

/** The folder under the repository root holding the hand-written harness files the sync copies. */
export const HARNESS_FILES_DIR = "scripts/agents/harness-files";

/** The hand-written harness files, by the path they are copied to. */
export const HARNESS_FILES = [".codex/hooks.json", ".opencode/plugins/efn-guards.js"];

/** The harness a hand-written harness file belongs to: `.codex/hooks.json` → `codex`. */
export const harnessOf = (target) => target.split("/")[0].replace(/^\./, "");

/** Where the source of a hand-written harness file lives: `.codex/hooks.json` → `scripts/agents/harness-files/codex/hooks.json`. */
export const harnessFileSource = (target) => `${HARNESS_FILES_DIR}/${target.replace(/^\./, "")}`;

/** Where every generated file lives; the sync writes nothing outside these (`.claude/settings.json` aside). */
export const GENERATED_ROOTS = [
  ".agents/skills/",
  ".codex/agents/",
  ".codex/config.toml",
  ".codex/rules/",
  ".opencode/agents/",
  ".opencode/commands/",
  "opencode.json",
  ...HARNESS_FILES,
];

/** The same, as OpenCode edit rules (project-relative, `*` crossing folders). */
const GENERATED_GLOBS = [
  ".agents/skills/*",
  MANIFEST,
  ".codex/agents/*",
  ".codex/config.toml",
  ".codex/rules/*",
  ".opencode/agents/*",
  ".opencode/commands/*",
  "opencode.json",
  ...HARNESS_FILES,
];

/** Claude Code tools that change files: an agent with none of them is read-only. */
const EDIT_TOOLS = new Set(["Edit", "Write", "MultiEdit", "NotebookEdit"]);

/** The browser server's tools, as a Claude agent lists them. */
const PLAYWRIGHT = /^mcp__playwright__/;


/**
 * A markdown file's frontmatter (flat `key: value` lines, as every file under `.claude/` uses)
 * and body. A value written in double quotes is read as a JSON string; anything else is taken
 * as written.
 */
export function parseFrontmatter(text) {
  const match = String(text).match(/^---\r?\n(?:([\s\S]*?)\r?\n)?---\r?\n?/);
  if (!match) return { data: {}, body: String(text) };
  const data = {};
  for (const line of (match[1] ?? "").split(/\r?\n/)) {
    const kv = line.match(/^([A-Za-z][\w-]*):\s*(.*)$/);
    if (!kv) continue;
    let value = kv[2].trim();
    if (/^".*"$/.test(value)) {
      try {
        value = JSON.parse(value);
      } catch {
        value = value.slice(1, -1);
      }
    }
    data[kv[1]] = value;
  }
  return { data, body: String(text).slice(match[0].length) };
}

/** A Claude `tools:` line as a list. */
export function toolList(tools) {
  return String(tools ?? "")
    .split(",")
    .map((t) => t.trim())
    .filter(Boolean);
}

/** An agent that lists no tool which changes files. One that names no tools at all has every tool. */
export function isReadOnly(tools) {
  const list = toolList(tools);
  return list.length > 0 && !list.some((t) => EDIT_TOOLS.has(t));
}

/** The browser tools an agent lists, by their own names (`browser_navigate`), in its order. */
export const playwrightTools = (tools) => toolList(tools).filter((t) => PLAYWRIGHT.test(t)).map((t) => t.replace(PLAYWRIGHT, ""));

/** An agent that lists any of the browser server's tools. */
export const usesPlaywright = (tools) => playwrightTools(tools).length > 0;

/** A string as a TOML multi-line basic string. */
function tomlMultiline(text) {
  const escaped = String(text)
    .replace(/\\/g, "\\\\")
    .replace(/"/g, '\\"')
    .replace(/\r/g, "\\r")
    .replace(/[\u0000-\u0008\u000b\u000c\u000e-\u001f\u007f]/g, (c) => `\\u${c.charCodeAt(0).toString(16).padStart(4, "0")}`);
  return `"""\n${escaped}"""`;
}

/** A string as a TOML (and YAML) double-quoted string: JSON's escapes are valid in both. DEL, which JSON leaves bare, TOML refuses. */
const quoted = (text) => JSON.stringify(String(text)).replace(/\u007f/g, "\\u007f");

/** `.claude/agents/<name>.md` → `.codex/agents/<name>.toml`. */
export function toCodexAgent(name, text) {
  const { data, body } = parseFrontmatter(text);
  return [
    `# ${generatedNote(`.claude/agents/${name}.md`)}`,
    `name = ${quoted(data.name || name)}`,
    `description = ${quoted(data.description ?? "")}`,
    `developer_instructions = ${tomlMultiline(body.replace(/^\s*\n/, ""))}`,
    "",
  ].join("\n");
}

/**
 * The OpenCode permission rules an agent gets: a read-only agent may not edit, write or patch, and
 * the `playwright` server's tools are denied but for the ones the agent lists — the same tools it
 * has in Claude Code, no more. OpenCode applies the last rule that matches, so each allow follows
 * the deny.
 */
export function openCodePermissions(tools) {
  const rules = [];
  if (isReadOnly(tools)) {
    for (const action of ["edit", "write", "patch"]) rules.push({ action, resource: "*", effect: "deny" });
  }
  rules.push({ action: "playwright_*", resource: "*", effect: "deny" });
  for (const tool of playwrightTools(tools)) rules.push({ action: `playwright_${tool}`, resource: "*", effect: "allow" });
  return rules;
}

/** `.claude/agents/<name>.md` → `.opencode/agents/<name>.md`. */
export function toOpenCodeAgent(name, text) {
  const { data, body } = parseFrontmatter(text);
  const rules = openCodePermissions(data.tools);
  const lines = [
    "---",
    `# ${generatedNote(`.claude/agents/${name}.md`)}`,
    `description: ${quoted(data.description ?? "")}`,
    "mode: subagent",
  ];
  if (rules.length > 0) {
    lines.push("permissions:");
    for (const r of rules) lines.push(`  - { action: ${quoted(r.action)}, resource: ${quoted(r.resource)}, effect: ${r.effect} }`);
  }
  lines.push("---", "");
  return lines.join("\n") + body;
}

/** `.claude/commands/<name>.md` → `.opencode/commands/<name>.md`: the description and the body, `$ARGUMENTS` and all. */
export function toOpenCodeCommand(name, text) {
  const { data, body } = parseFrontmatter(text);
  return ["---", `# ${generatedNote(`.claude/commands/${name}.md`)}`, `description: ${quoted(data.description ?? "")}`, "---", ""].join("\n") + body;
}

/**
 * `.claude/commands/<name>.md` → `.agents/skills/<name>/SKILL.md`. Codex has no project commands,
 * so a command becomes a skill run as `$<name> <arguments>`. The body is kept; `/<command>` for any
 * command becomes `$<command>`, Codex's way to run it, and a line says what `$ARGUMENTS` means.
 */
export function toCodexCommandSkill(name, text, commandNames = [name]) {
  const { data, body } = parseFrontmatter(text);
  const hint = data["argument-hint"] ? ` (${data["argument-hint"]})` : "";
  const intro = body.includes("$ARGUMENTS")
    ? `Run as \`$${name} <arguments>\`${hint}. Below, \`$ARGUMENTS\` stands for the text given after \`$${name}\`.\n\n`
    : "";
  const description = `${data.description ?? ""} — run as $${name}`.replace(/^ — /, "");
  return (
    ["---", `# ${generatedNote(`.claude/commands/${name}.md`)}`, `name: ${quoted(name)}`, `description: ${quoted(description)}`, "---", ""].join("\n") +
    intro +
    codexCommandRefs(intro ? body.replace(/^\s*\n/, "") : body, commandNames)
  );
}

/** `/spec-build` → `$spec-build` for each known command, where it stands as a command and not inside a path. */
export function codexCommandRefs(text, commandNames) {
  if (commandNames.length === 0) return text;
  const names = [...commandNames].sort((a, b) => b.length - a.length).map((n) => n.replace(/[-]/g, "\\-"));
  // Not followed by a word or path character: `/spec.md` and `/spec/x` are paths, `/check.` ends a sentence.
  const re = new RegExp(`(^|[\\s\`(*"'])/(${names.join("|")})(?![\\w/-]|\\.[\\w/])`, "gm");
  return text.replace(re, (_, before, cmd) => `${before}$${cmd}`);
}

/**
 * Every file the sync owns, from the sources.
 *
 * @param {object} sources
 * @param {Map<string, Map<string, Buffer|string>>} sources.skills  skill name → (path inside the skill → bytes)
 * @param {Map<string, string>} sources.agents     name → text
 * @param {Map<string, string>} sources.commands   name → text
 * @param {object} [sources.mcpJson]                `.mcp.json`, parsed
 * @param {string} [sources.settingsText]           `.claude/settings.json`, as text
 * @param {Record<string, string[]>} [sources.deniedMcpTools]  server → tools no agent may call
 * @param {number} [sources.projectDocMaxBytes]     Codex's guide size cap
 * @param {Map<string, Buffer|string>} [sources.harnessFiles]  target path (one of HARNESS_FILES) → bytes of its hand-written source
 * @param {string[]} [sources.harnesses]            the harnesses written (`harnesses.enabled`); the default, both
 * @returns {{ files: Map<string, Buffer|string>, manifest: object, problems: string[], settings: string|null, skipped: object[] }}
 *   settings: `.claude/settings.json` as it should read, or null when there is none.
 */
export function plan({ skills, agents, commands, mcpJson = {}, settingsText = null, deniedMcpTools = {}, projectDocMaxBytes = 131072, harnessFiles = new Map(), harnesses = ["codex", "opencode"] }) {
  const files = new Map();
  const problems = [];
  // Claude Code reads .claude/ itself; only the harnesses enabled get a copy. The manifest and
  // Claude's denied MCP tools are written whichever are.
  const codex = harnesses.includes("codex");
  const opencode = harnesses.includes("opencode");

  for (const target of HARNESS_FILES) {
    if (harnesses.includes(harnessOf(target)) && harnessFiles.has(target)) files.set(target, harnessFiles.get(target));
  }

  for (const name of [...commands.keys()]) {
    if (skills.has(name)) problems.push(`.claude/commands/${name}.md and .claude/skills/${name}/ would both become .agents/skills/${name}/; rename one.`);
  }

  // .agents/skills/ is Codex's: OpenCode reads .claude/skills/ itself and has its own commands.
  if (codex) {
    for (const [skill, entries] of [...skills].sort(([a], [b]) => a.localeCompare(b))) {
      for (const [rel, bytes] of entries) files.set(`.agents/skills/${skill}/${rel}`, bytes);
    }
  }

  const commandNames = [...commands.keys()].sort();
  for (const name of commandNames) {
    const text = commands.get(name);
    if (opencode) files.set(`.opencode/commands/${name}.md`, toOpenCodeCommand(name, text));
    // Codex has no project commands, so each becomes a skill there; no other harness gets one.
    if (codex && !skills.has(name)) files.set(`.agents/skills/${name}/SKILL.md`, toCodexCommandSkill(name, text, commandNames));
  }

  const subagents = [...agents.keys()].sort();
  const readOnly = [];
  const playwright = {};
  for (const name of subagents) {
    const text = agents.get(name);
    const { data } = parseFrontmatter(text);
    if (data.name && data.name !== name) problems.push(`.claude/agents/${name}.md names itself '${data.name}'; the file name is what every harness calls it.`);
    if (isReadOnly(data.tools)) readOnly.push(name);
    if (usesPlaywright(data.tools)) playwright[name] = playwrightTools(data.tools);
    if (codex) files.set(`.codex/agents/${name}.toml`, toCodexAgent(name, text));
    if (opencode) files.set(`.opencode/agents/${name}.md`, toOpenCodeAgent(name, text));
  }

  let permissions = {};
  if (settingsText !== null) {
    try {
      permissions = JSON.parse(settingsText).permissions ?? {};
    } catch (err) {
      problems.push(`.claude/settings.json does not parse (${err.message}).`);
    }
  }
  const servers = mcpServers(mcpJson);
  // A server named here that .mcp.json does not start would deny nothing in Codex, silently.
  const serverNames = new Set(servers.map((s) => s.name));
  for (const [server, tools] of Object.entries(deniedMcpTools ?? {})) {
    if (!serverNames.has(server)) problems.push(`hooks.deniedMcpTools names '${server}', which .mcp.json does not start (servers: ${[...serverNames].join(", ") || "none"}).`);
    const repeated = tools.filter((t, i) => tools.indexOf(t) !== i);
    if (repeated.length > 0) problems.push(`hooks.deniedMcpTools.${server} lists ${[...new Set(repeated)].join(", ")} more than once.`);
  }
  const translated = translatePermissions(permissions);
  const commandSkills = commandNames.filter((n) => !skills.has(n));
  if (codex) {
    files.set(".codex/config.toml", toCodexConfig({ servers, deniedMcpTools, projectDocMaxBytes }));
    files.set(".codex/rules/project.rules", toCodexRules(translated));
  }
  // OpenCode hides the command skills whether or not Codex is on (a rule for a skill that is not
  // there denies nothing), so its file never depends on which other harnesses are enabled.
  if (opencode) files.set("opencode.json", toOpenCodeConfig({ servers, deniedMcpTools, translated, commandSkills, generatedGlobs: GENERATED_GLOBS }));
  const settings = settingsText !== null && problems.length === 0 ? claudeSettingsText(settingsText, deniedMcpTools) : null;

  const manifest = {
    "//": "generated by pnpm agents:sync from .claude/: every file it wrote (it removes only these), the subagents the path guard holds to read-only or keeps from the browser, and the command skills OpenCode hides.",
    agents: { subagents, readOnly, playwright },
    commandSkills,
    files: [...files.keys(), MANIFEST].sort(),
  };
  files.set(MANIFEST, `${JSON.stringify(manifest, null, 2)}\n`);
  return { files, manifest, problems, settings, skipped: translated.skipped.filter((x) => harnesses.includes(x.harness)) };
}

/**
 * What a sync changes, given what the manifest last recorded and what is on disk.
 *
 * @param {Map<string, Buffer|string>} wanted     path → contents, from `plan`
 * @param {string[]} previous                     the files the last manifest lists
 * @param {(path: string) => Buffer|null} read    the file on disk, or null when there is none
 * @returns {{ write: string[], remove: string[], foreign: string[] }}
 *   write: missing or different; remove: generated last time, no longer wanted; foreign: a file
 *   in the way that the sync did not write, which it refuses to overwrite.
 */
export function diffAgainstDisk(wanted, previous, read) {
  const owned = new Set(previous);
  const write = [];
  const foreign = [];
  for (const [path, contents] of wanted) {
    const current = read(path);
    if (current !== null && Buffer.compare(current, Buffer.from(contents)) === 0) continue;
    if (current !== null && !owned.has(path)) foreign.push(path);
    else write.push(path);
  }
  // The manifest is a committed file anyone can edit: only a plain path under a generated folder,
  // or a generated file itself (never a neighbour such as opencode.jsonc), is removed.
  const removable = (p) =>
    GENERATED_ROOTS.some((r) => (r.endsWith("/") ? p.startsWith(r) : p === r)) && !p.split("/").includes("..") && !p.includes("\\");
  const remove = previous.filter((p) => !wanted.has(p) && removable(p) && read(p) !== null);
  return { write, remove, foreign };
}

/** The generated folders that mirror one `.claude` file each (everything else is built from several). */
export const MIRROR_ROOTS = [".agents/skills/", ".codex/agents/", ".opencode/agents/", ".opencode/commands/"];

/**
 * The mirrors a template overlay must carry. An overlay (`src/<template>/overlay/` in the template
 * repository) replaces some `.claude` files in the projects generated from it, and the generator
 * copies the committed mirrors rather than running the sync, so the overlay carries the mirrors
 * of what it replaces: every file whose copy differs once its sources stand in for the root's.
 *
 * Anything else the overlay would change (the manifest, `opencode.json`, the Codex config) is a
 * problem: a generated project takes those from the root, so its sync check would fail.
 *
 * @param {{ skills: Map<string, Map<string, Buffer|string>>, agents: Map<string, string>, commands: Map<string, string> }} base
 *   the root's `.claude` sources
 * @param {{ skills: Map<string, Map<string, Buffer|string>>, agents: Map<string, string>, commands: Map<string, string> }} overlay
 *   the overlay's `.claude` sources: a skill file replaces that file only, an agent or command the whole file
 * @param {object} rest  the other `plan` sources (mcpJson, settingsText, deniedMcpTools, projectDocMaxBytes)
 * @returns {{ files: Map<string, Buffer|string>, problems: string[] }}  paths relative to the overlay
 */
export function overlayMirrors(base, overlay, rest = {}) {
  const skills = new Map([...base.skills].map(([name, entries]) => [name, new Map(entries)]));
  for (const [name, entries] of overlay.skills) skills.set(name, new Map([...(skills.get(name) ?? []), ...entries]));
  const before = plan({ ...rest, ...base });
  const after = plan({ ...rest, skills, agents: new Map([...base.agents, ...overlay.agents]), commands: new Map([...base.commands, ...overlay.commands]) });
  const problems = [...after.problems];
  const files = new Map();
  for (const [path, contents] of after.files) {
    const was = before.files.get(path);
    if (was !== undefined && Buffer.compare(Buffer.from(was), Buffer.from(contents)) === 0) continue;
    if (MIRROR_ROOTS.some((r) => path.startsWith(r))) files.set(path, contents);
    else problems.push(`the overlay changes ${path}, which a generated project takes from the root; keep the overlay to files that replace a root file of the same name, with the same tools.`);
  }
  return { files, problems };
}
