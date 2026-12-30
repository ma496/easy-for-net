import { strict as assert } from "node:assert";
import { spawnSync } from "node:child_process";
import { existsSync, readFileSync, readdirSync } from "node:fs";
import { join } from "node:path";
import { test } from "node:test";
import { REPO_ROOT } from "../lib/project-config.mjs";

/**
 * Claude Code, Codex and OpenCode share AGENTS.md, .agents/skills and scripts/guard.mjs. Only their
 * configuration comes in three formats, each written by hand, so this holds the three to each other.
 */
const read = (...path) => readFileSync(join(REPO_ROOT, ...path), "utf8");
const claude = JSON.parse(read(".claude", "settings.json"));
const codex = read(".codex", "config.toml");
const opencode = JSON.parse(read("opencode.json"));

test("the three agents start the same MCP servers", () => {
  const servers = Object.fromEntries(Object.entries(JSON.parse(read(".mcp.json")).mcpServers).map(([name, s]) => [name, [s.command, ...s.args]]));
  const inCodex = [...codex.matchAll(/^\[mcp_servers\.(\w+)\]\ncommand = "(\w+)"\nargs = (\[.*\])/gm)].map(([, name, command, args]) => [name, [command, ...JSON.parse(args)]]);
  assert.deepEqual(Object.fromEntries(inCodex), servers);
  assert.deepEqual(Object.fromEntries(Object.entries(opencode.mcp.servers).map(([name, s]) => [name, s.command])), servers);
  assert.deepEqual([...claude.enabledMcpjsonServers].sort(), Object.keys(servers).sort());
});

test("the three agents turn off the same Redis tools", () => {
  const disabled = JSON.parse(codex.match(/^disabled_tools = (\[.*\])$/m)[1]).sort();
  const denied = (names, prefix) => names.filter((n) => n.startsWith(prefix)).map((n) => n.slice(prefix.length)).sort();
  assert.ok(disabled.includes("set") && disabled.includes("delete"));
  assert.deepEqual(denied(claude.permissions.deny, "mcp__redis__"), disabled);
  assert.deepEqual(denied(opencode.permissions.filter((p) => p.effect === "deny").map((p) => p.action), "redis_"), disabled);
});

test("the three agents run the guard", async () => {
  assert.match(JSON.stringify(claude.hooks.PreToolUse), /scripts\/guard\.mjs/);
  assert.match(read(".codex", "hooks.json"), /scripts\/guard\.mjs.*\|\| exit 2/);

  let before;
  const { default: plugin } = await import("../../.opencode/plugins/guard.js");
  await plugin.setup({ tool: { hook: async (_, handler) => (before = handler) } });
  assert.throws(() => before({ tool: "shell", input: { command: "git reset --hard" } }), /Blocked/);
  assert.throws(() => before({ tool: "read", input: { path: ".env" } }), /secrets/);
  before({ tool: "shell", input: { command: "git status" } });
});

test("every skill names itself, and one only the user starts says so to every agent", () => {
  const skills = join(REPO_ROOT, ".agents", "skills");
  for (const name of readdirSync(skills)) {
    const text = readFileSync(join(skills, name, "SKILL.md"), "utf8");
    assert.match(text, new RegExp(`^---\\r?\\nname: ${name}\\r?$`, "m"), name);
    // Claude Code and OpenCode read the frontmatter, Codex agents/openai.yaml.
    const codexPolicy = join(skills, name, "agents", "openai.yaml");
    const userOnlyInCodex = existsSync(codexPolicy) && /allow_implicit_invocation: false/.test(readFileSync(codexPolicy, "utf8"));
    assert.equal(userOnlyInCodex, /^disable-model-invocation: true/m.test(text), name);
  }
});

test("CLAUDE.md only imports AGENTS.md, and the skills link is not committed", () => {
  assert.equal(read("CLAUDE.md").trim(), "@AGENTS.md");
  const ignored = spawnSync("git", ["check-ignore", "-q", "--no-index", ".claude/skills"], { cwd: REPO_ROOT });
  if (existsSync(join(REPO_ROOT, ".git"))) assert.equal(ignored.status, 0);
});
