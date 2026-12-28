import { strict as assert } from "node:assert";
import { test } from "node:test";
import { appArg, config, enabledHarnesses, selectApp, validateConfig } from "../lib/project-config.mjs";

const valid = () => structuredClone(config);

test("the committed agentic.config.json is valid", () => {
  assert.deepEqual(validateConfig(config), []);
});

test("an invalid department regex is refused rather than silently dropped", () => {
  const cfg = valid();
  cfg.departments[0].match = ["(unclosed"];
  assert.match(validateConfig(cfg).join("\n"), /departments\[0\].*invalid regular expression/);
});

test("an agent may appear once per phase, not twice in one", () => {
  const cfg = valid();
  cfg.departments.push({ ...cfg.departments.at(-1) });
  assert.match(validateConfig(cfg).join("\n"), /listed twice/);
});

test("a skill without match paths is refused, since nothing else can make it owed", () => {
  for (const entry of [{ skill: "orphan-skill" }, { skill: "orphan-skill", match: [] }, { skill: "orphan-skill", brief: "x" }]) {
    const cfg = valid();
    cfg.skills.push(entry);
    assert.match(validateConfig(cfg).join("\n"), /orphan-skill.*needs `match` paths/, JSON.stringify(entry));
  }
});

test("a department with neither match nor always is refused", () => {
  const cfg = valid();
  cfg.departments.push({ agent: "orphan", phase: "review" });
  assert.match(validateConfig(cfg).join("\n"), /orphan.*needs `match` paths or `always: true`/);
});

test("harnesses.enabled lists only Codex and OpenCode, each once", () => {
  for (const ok of [[], ["codex"], ["opencode"], ["codex", "opencode"], ["opencode", "codex"]]) {
    const cfg = valid();
    cfg.harnesses.enabled = ok;
    assert.deepEqual(validateConfig(cfg), [], JSON.stringify(ok));
  }
  for (const [bad, says] of [
    [["claude"], /Claude Code is always on/],
    [["codex", "cursor"], /unknown harness "cursor"/],
    [["codex", "codex"], /lists codex more than once/],
    ["codex", /harnesses\.enabled must be an array/],
    [null, /harnesses\.enabled must be an array/],
  ]) {
    const cfg = valid();
    cfg.harnesses.enabled = bad;
    assert.match(validateConfig(cfg).join("\n"), says, JSON.stringify(bad));
  }
});

test("the enabled harnesses read defensively: known names only, in a fixed order, none for a broken value", () => {
  assert.deepEqual(enabledHarnesses({ harnesses: { enabled: ["opencode", "codex", "claude", "x"] } }), ["codex", "opencode"]);
  for (const broken of [{}, { harnesses: null }, { harnesses: { enabled: "codex" } }, null]) assert.deepEqual(enabledHarnesses(broken), []);
});

test("Codex's guide size is a positive whole number of bytes", () => {
  for (const bad of [0, -1, 1.5, "131072", null]) {
    const cfg = valid();
    cfg.harnesses.codex.projectDocMaxBytes = bad;
    assert.match(validateConfig(cfg).join("\n"), /harnesses\.codex\.projectDocMaxBytes/, JSON.stringify(bad));
  }
});

test("a harnesses key hand-edited to null still leaves the guards guarding", async () => {
  // The guards import project-config.mjs; a value read at import time that throws would crash
  // them, and a crashed hook lets the call through. Run the real shell guard on a broken copy.
  const { mkdtempSync, writeFileSync } = await import("node:fs");
  const { join } = await import("node:path");
  const { tmpdir } = await import("node:os");
  const { spawnSync } = await import("node:child_process");
  const { REPO_ROOT } = await import("../lib/project-config.mjs");
  for (const harnesses of [null, { codex: null }, "x"]) {
    const cfg = valid();
    cfg.harnesses = harnesses;
    const file = join(mkdtempSync(join(tmpdir(), "harnesses-null-")), "agentic.config.json");
    writeFileSync(file, JSON.stringify(cfg));
    const run = spawnSync(process.execPath, [join(REPO_ROOT, ".claude", "hooks", "guard-bash.mjs")], {
      input: JSON.stringify({ tool_name: "Bash", tool_input: { command: "git reset --hard" } }),
      env: { ...process.env, AGENTIC_CONFIG: file },
      encoding: "utf8",
    });
    assert.equal(run.status, 2, `harnesses = ${JSON.stringify(harnesses)}: ${run.stderr}`);
    assert.match(validateConfig(cfg).join("\n"), /harnesses\.codex\.projectDocMaxBytes/);
  }
});

// --- apps ----------------------------------------------------------------------------
const TWO_APPS = [
  { name: "multi-tenant", backend: "src/multi-tenant/backend", web: "src/multi-tenant/frontend/web" },
  { name: "user-facing", backend: "src/user-facing/backend", web: "src/user-facing/frontend/web" },
];

test("selectApp picks the named app, else the first", () => {
  assert.equal(selectApp("user-facing", TWO_APPS).name, "user-facing");
  assert.equal(selectApp(undefined, TWO_APPS).name, "multi-tenant");
  assert.equal(selectApp("", TWO_APPS).name, "multi-tenant");
});

test("selectApp refuses an unknown app rather than acting on another", () => {
  assert.throws(() => selectApp("single", TWO_APPS), /Unknown app "single"/);
});

test("appArg reads --app's value", () => {
  assert.equal(appArg(["--no-docker", "--app", "user-facing"]), "user-facing");
  assert.equal(appArg(["--no-docker"]), undefined);
});

test("the repository's own config lists valid apps", () => {
  assert.ok(config.apps.length >= 1);
  assert.deepEqual(validateConfig(config).filter((p) => p.startsWith("apps")), []);
});

test("validateConfig refuses empty, incomplete and duplicate apps", () => {
  const problems = (apps) => validateConfig({ ...config, apps }).filter((p) => p.startsWith("apps"));
  assert.equal(problems([]).length, 1);
  assert.equal(problems([{ name: "x", backend: "src/backend" }]).length, 1);
  assert.equal(problems([TWO_APPS[0], { ...TWO_APPS[1], name: "multi-tenant" }]).length, 1);
  assert.deepEqual(problems(TWO_APPS), []);
});

test("a protected path is a regular expression or { pattern, message }", () => {
  const withPaths = (protectedPaths) => ({ ...structuredClone(config), hooks: { ...config.hooks, protectedPaths } });
  assert.deepEqual(validateConfig(withPaths(["/generated/", { pattern: "/\\.codex/", message: "is generated." }])), []);
  for (const bad of [["("], [{ message: "no pattern" }], [{ pattern: "(" }], [42], "/generated/"]) {
    assert.match(validateConfig(withPaths(bad)).join("\n"), /hooks\.protectedPaths/, JSON.stringify(bad));
  }
});

test("the opt-in git commands are true or false, and a missing one means false", () => {
  for (const key of ["allowLocalMerge", "allowBranchForceDelete"]) {
    const cfg = valid();
    cfg.hooks[key] = "yes";
    assert.match(validateConfig(cfg).join("\n"), new RegExp(`hooks\\.${key} must be true or false`));
    delete cfg.hooks[key];
    assert.deepEqual(validateConfig(cfg), []);
  }
});
