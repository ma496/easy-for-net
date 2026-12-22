import { strict as assert } from "node:assert";
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { test } from "node:test";
import {
  claudeSettingsText,
  mcpTool,
  openCodeFileRules,
  parseEntry,
  pathGlob,
  shellGlob,
  shellPrefix,
  toCodexConfig,
  toCodexRules,
  toOpenCodeConfig,
  translatePermissions,
} from "../lib/harness-config.mjs";
import { config, ENABLED_HARNESSES, REPO_ROOT } from "../lib/project-config.mjs";

test("entries: a tool and its pattern, or a bare tool name", () => {
  assert.deepEqual(parseEntry("Bash(git status*)"), { tool: "Bash", pattern: "git status*" });
  assert.deepEqual(parseEntry("mcp__redis__set"), { tool: "mcp__redis__set", pattern: null });
  assert.deepEqual(mcpTool("mcp__redis__set_vector_in_hash"), { server: "redis", tool: "set_vector_in_hash" });
  assert.equal(mcpTool("Read"), null);
});

test("shell patterns as Codex word prefixes", () => {
  assert.deepEqual(shellPrefix("pnpm gate *"), { words: ["pnpm", "gate"], exact: false });
  assert.deepEqual(shellPrefix("pnpm typecheck:*"), { words: ["pnpm", "typecheck"], exact: false });
  assert.deepEqual(shellPrefix("git status*"), { words: ["git", "status"], exact: false });
  assert.deepEqual(shellPrefix("pnpm gate"), { words: ["pnpm", "gate"], exact: true });
  assert.equal(shellPrefix("grep * .env"), null);
  assert.equal(shellPrefix("*"), null);
  assert.equal(shellGlob("pnpm typecheck:*"), "pnpm typecheck*");
  assert.equal(pathGlob("./.env"), ".env");
  assert.equal(pathGlob("**/.env"), "**/.env");
});

test("translation: what each harness can express, and what is left to the guards", () => {
  const { codexRules, openCode, skipped } = translatePermissions({
    allow: ["Bash(pnpm gate)", "Bash(pnpm gate *)", "Bash(git branch)", "PowerShell(pnpm gate *)", "mcp__playwright__browser_click", "WebFetch(domain:x)"],
    ask: ["Bash(git push*)"],
    deny: ["Bash(cat .env)", "Bash(grep * .env)", "Bash(rm -rf /*)", "Read(**/.env)", "mcp__redis__set"],
  });
  const rule = (words, decision) => codexRules.some((r) => r.words.join(" ") === words && r.decision === decision);
  assert.ok(rule("pnpm gate", "allow"));
  assert.equal(codexRules.filter((r) => r.words.join(" ") === "pnpm gate").length, 1, "Bash and PowerShell share one rule");
  assert.ok(rule("git push", "prompt"));
  assert.ok(rule("cat .env", "forbidden"), "an exact deny may be widened: it errs toward refusing");
  assert.ok(rule("rm -rf /", "forbidden"));
  // An exact allow on its own would allow more than Claude does as a prefix: left out.
  assert.ok(!codexRules.some((r) => r.words.join(" ") === "git branch"));

  const left = (harness, source) => skipped.some((s) => s.harness === harness && s.source === source);
  assert.ok(left("codex", "Bash(git branch)"));
  assert.ok(left("codex", "Bash(grep * .env)"));
  assert.ok(left("codex", "Bash(rm -rf /*)"), "a deny narrowed to whole words is reported");
  assert.ok(left("codex", "Read(**/.env)"));
  assert.ok(left("codex", "mcp__playwright__browser_click"));
  assert.ok(left("codex", "WebFetch(domain:x)") && left("opencode", "WebFetch(domain:x)"));
  assert.ok(!left("codex", "mcp__redis__set"), "a denied MCP tool reaches Codex as disabled_tools");

  const oc = (action, resource, effect) => openCode.some((r) => r.action === action && r.resource === resource && r.effect === effect);
  assert.ok(oc("shell", "pnpm gate", "allow"));
  assert.ok(oc("shell", "grep * .env", "deny"));
  assert.ok(oc("shell", "git push*", "ask"));
  assert.ok(oc("read", "**/.env", "deny"));
  assert.ok(oc("playwright_browser_click", "*", "allow"));
  assert.ok(oc("redis_set", "*", "deny"));
});

test("OpenCode config: Claude's precedence as last-match order, file rules, hidden command skills", () => {
  const translated = translatePermissions({ allow: ["Bash(cat *)"], ask: ["Bash(git push*)"], deny: ["Bash(cat .env)"] });
  const json = JSON.parse(
    toOpenCodeConfig({
      servers: [{ name: "redis", command: "node", args: ["scripts/mcp/redis.mjs"], env: {} }],
      deniedMcpTools: { redis: ["set"] },
      translated,
      commandSkills: ["spec-plan"],
      generatedGlobs: ["opencode.json"],
    }),
  );
  assert.equal(json.$schema, "https://opencode.ai/config.json");
  assert.deepEqual(Object.keys(json).sort(), ["$schema", "mcp", "permissions"], "OpenCode's schema allows no other key");
  assert.deepEqual(json.mcp.servers.redis, { type: "local", command: ["node", "scripts/mcp/redis.mjs"], codemode: false });
  const at = (action, resource) => json.permissions.findIndex((r) => r.action === action && r.resource === resource);
  assert.ok(at("shell", "cat *") < at("shell", "git push*") && at("shell", "git push*") < at("shell", "cat .env"), "allow, then ask, then deny");
  assert.ok(at("redis_set", "*") >= 0);
  assert.ok(at("skill", "spec-plan") >= 0);
  assert.ok(at("edit", "opencode.json") >= 0);
  assert.ok(at("read", "*.env") < at("read", "*.env*.example"), "the template allow follows the secret deny");
});

test("OpenCode config: a hand-written deny comes after every generated allow, so none undoes it", () => {
  const translated = translatePermissions({ allow: ["mcp__playwright__browser_click"], deny: ["Read(**/.env.example)", "Bash(cat *)"] });
  const json = JSON.parse(
    toOpenCodeConfig({ servers: [], deniedMcpTools: { redis: ["set"] }, translated, commandSkills: [], generatedGlobs: [] }),
  );
  const at = (action, resource) => json.permissions.findIndex((r) => r.action === action && r.resource === resource);
  assert.ok(at("read", "**/.env.example") > at("read", "*.env*.example"), "the template allow must not follow the deny");
  const lastAllow = json.permissions.findLastIndex((r) => r.effect === "allow");
  const firstDeny = json.permissions.findIndex((r) => r.effect === "deny" && r.resource === "**/.env.example");
  assert.ok(firstDeny > lastAllow, "no allow of any kind follows a hand-written deny");
  assert.ok(at("redis_set", "*") > lastAllow);
});

test("OpenCode file rules: secrets unreadable and unwritable but their templates, build output unwritable", () => {
  const rules = openCodeFileRules([]);
  const has = (action, resource, effect) => rules.some((r) => r.action === action && r.resource === resource && r.effect === effect);
  for (const action of ["read", "edit"]) {
    assert.ok(has(action, "*.env", "deny") && has(action, "*.env.*", "deny") && has(action, "*.env*.example", "allow"));
    assert.ok(has(action, "*appsettings.Development.json", "deny"));
  }
  assert.ok(has("edit", "*/bin/*", "deny") && has("edit", "bin/*", "deny"));
  assert.ok(!has("read", "*/bin/*", "deny"), "reading build output is fine");
});

test("Codex config: the guide cap, the sandbox, servers and their disabled tools", () => {
  const toml = toCodexConfig({
    servers: [
      { name: "redis", command: "node", args: ["scripts/mcp/redis.mjs"], env: {} },
      { name: "playwright", command: "node", args: ["scripts/mcp/playwright.mjs"], env: { A: "1" } },
    ],
    deniedMcpTools: { redis: ["set", "delete"] },
    projectDocMaxBytes: 131072,
  });
  assert.match(toml, /^project_doc_max_bytes = 131072$/m);
  assert.match(toml, /^sandbox_mode = "workspace-write"$/m);
  assert.doesNotMatch(toml, /network_access/, "the sandbox keeps the network off; a command needing it asks");
  assert.match(toml, /\[mcp_servers\.redis\]\ncommand = "node"\nargs = \["scripts\/mcp\/redis\.mjs"\]\n# .*\ndisabled_tools = \["set", "delete"\]/);
  assert.doesNotMatch(toml.split("[mcp_servers.playwright]")[1], /disabled_tools/);
  assert.match(toml, /\[mcp_servers\.playwright\.env\]\nA = "1"/);
});

test("Codex rules: one prefix rule a line, the inexpressible listed as comments", () => {
  const text = toCodexRules(translatePermissions({ allow: ["Bash(git status*)", "Bash(git branch)"] }));
  assert.match(text, /^prefix_rule\(pattern = \["git", "status"\], decision = "allow"\)  # Bash\(git status\*\)$/m);
  assert.match(text, /^#   Bash\(git branch\) \(an exact command, which a prefix rule would widen\)$/m);
});

test("Claude settings: the denied MCP entries are generated, the hand-written ones kept in order", () => {
  const before = JSON.stringify({ permissions: { allow: ["Read"], deny: ["Bash(cat .env)", "mcp__redis__old", "mcp__other__x"] } }, null, 2);
  const after = JSON.parse(claudeSettingsText(before, { redis: ["set", "delete"] }));
  assert.deepEqual(after.permissions.deny, ["Bash(cat .env)", "mcp__other__x", "mcp__redis__set", "mcp__redis__delete"]);
  assert.deepEqual(after.permissions.allow, ["Read"]);
  assert.ok(!claudeSettingsText(before, {}).endsWith("\n"), "a missing final newline stays missing");
});

test("every enabled harness denies the same Redis tools: the one list in hooks.deniedMcpTools", () => {
  const denied = config.hooks.deniedMcpTools?.redis ?? [];
  assert.ok(denied.includes("set") && denied.includes("delete"), "the Redis writing tools are listed");

  const settings = JSON.parse(readFileSync(join(REPO_ROOT, ".claude", "settings.json"), "utf8"));
  const claude = settings.permissions.deny.filter((e) => e.startsWith("mcp__redis__")).map((e) => e.slice("mcp__redis__".length));
  assert.deepEqual(claude, denied);

  if (ENABLED_HARNESSES.includes("codex")) {
    const toml = readFileSync(join(REPO_ROOT, ".codex", "config.toml"), "utf8");
    const codexLine = toml.split("[mcp_servers.redis]")[1].split("\n[")[0].match(/^disabled_tools = (\[.*\])$/m);
    assert.ok(codexLine, ".codex/config.toml disables tools on the redis server");
    assert.deepEqual(JSON.parse(codexLine[1]), denied);
  }

  if (ENABLED_HARNESSES.includes("opencode")) {
    const openCode = JSON.parse(readFileSync(join(REPO_ROOT, "opencode.json"), "utf8"));
    const ocDenied = openCode.permissions.filter((r) => r.action.startsWith("redis_") && r.effect === "deny").map((r) => r.action.slice("redis_".length));
    assert.deepEqual(ocDenied, denied);
    // No later rule may allow one again: OpenCode applies the last match.
    for (const tool of denied) {
      const last = openCode.permissions.filter((r) => r.action === `redis_${tool}` || r.action === "*" || r.action === "redis_*").at(-1);
      assert.equal(last.effect, "deny", tool);
    }
  }
});
