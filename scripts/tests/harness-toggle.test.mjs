import { strict as assert } from "node:assert";
import { spawnSync } from "node:child_process";
import { cpSync, existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { test } from "node:test";
import { checkHarnessNames, toggleHarnesses } from "../lib/harness-toggle.mjs";
import { REPO_ROOT } from "../lib/project-config.mjs";

// A config written the way people write it: aligned, inline objects, a regex holding braces.
const CONFIG = `{
  "project": { "name": "demo",   "workflow": "solo" },
  "hooks": {
    "deniedCommands": [{ "pattern": "a{2,}\\\\b[}{]", "message": "no" }]
  },
  "harnesses": {
    "enabled": ["codex"],
    "codex":   { "projectDocMaxBytes": 131072 }
  },
  "tests": { "roots": ["scripts/tests"] }
}
`;

/** The text outside the enabled array is byte for byte what it was. */
function onlyArrayChanged(before, after) {
  const strip = (t) => t.replace(/"enabled": \[[^\]]*\]/, '"enabled": X');
  assert.equal(strip(after), strip(before));
}

test("names: Claude is always on, an unknown name is refused, a repeat is dropped", () => {
  assert.match(checkHarnessNames(["claude"]).error, /Claude Code is always on/);
  assert.match(checkHarnessNames(["codex", "cursor"]).error, /Unknown harness "cursor"\. Known: codex, opencode/);
  assert.match(checkHarnessNames([]).error, /Name a harness/);
  assert.deepEqual(checkHarnessNames(["opencode", "codex", "opencode"]).names, ["opencode", "codex"]);
});

test("enable and disable rewrite the array and nothing else, in a fixed order", () => {
  const on = toggleHarnesses(CONFIG, "enable", ["opencode"]);
  assert.deepEqual(on.changed, ["opencode"]);
  assert.deepEqual(on.enabled, ["codex", "opencode"]);
  assert.match(on.text, /"enabled": \["codex", "opencode"\],/);
  onlyArrayChanged(CONFIG, on.text);

  const off = toggleHarnesses(on.text, "disable", ["codex"]);
  assert.deepEqual(off.enabled, ["opencode"]);
  onlyArrayChanged(CONFIG, off.text);

  const none = toggleHarnesses(off.text, "disable", ["opencode"]);
  assert.match(none.text, /"enabled": \[\],/);
  onlyArrayChanged(CONFIG, none.text);
  assert.deepEqual(JSON.parse(none.text).harnesses, { enabled: [], codex: { projectDocMaxBytes: 131072 } });
});

test("a harness already as asked changes nothing and says so", () => {
  const same = toggleHarnesses(CONFIG, "enable", ["codex"]);
  assert.deepEqual(same.changed, []);
  assert.deepEqual(same.unchanged, ["codex"]);
  assert.equal(same.text, CONFIG);
  const mixed = toggleHarnesses(CONFIG, "disable", ["opencode", "codex"]);
  assert.deepEqual(mixed.changed, ["codex"]);
  assert.deepEqual(mixed.unchanged, ["opencode"]);
});

test("a missing enabled key, or a missing harnesses object, is added and the rest left alone", () => {
  const noKey = CONFIG.replace('    "enabled": ["codex"],\n', "");
  const added = toggleHarnesses(noKey, "enable", ["opencode"]);
  assert.equal(added.text, noKey.replace('  "harnesses": {\n', '  "harnesses": {\n    "enabled": ["opencode"],\n'));

  const inline = `{ "harnesses": { "codex": { "projectDocMaxBytes": 1 } } }\n`;
  assert.equal(toggleHarnesses(inline, "enable", ["codex"]).text, `{ "harnesses": { "enabled": ["codex"], "codex": { "projectDocMaxBytes": 1 } } }\n`);
  assert.equal(toggleHarnesses(`{ "harnesses": {} }\n`, "enable", ["codex"]).text, `{ "harnesses": { "enabled": ["codex"] } }\n`);
  assert.equal(toggleHarnesses(`{\n  "harnesses": {\n  }\n}\n`, "enable", ["codex"]).text, `{\n  "harnesses": {\n    "enabled": ["codex"]\n  }\n}\n`);

  const noBlock = `{\n  "project": { "name": "demo" }\n}\n`;
  const block = toggleHarnesses(noBlock, "enable", ["codex"]);
  assert.equal(block.text, `{\n  "project": { "name": "demo" },\n  "harnesses": { "enabled": ["codex"] }\n}\n`);
  // disabling what is not there is a no-op, not an edit
  assert.equal(toggleHarnesses(noBlock, "disable", ["codex"]).text, noBlock);
});

test("a key of the same name at another depth is left alone", () => {
  const nested = `{\n  "other": { "harnesses": { "enabled": ["x"] } },\n  "harnesses": {\n    "codex": { "enabled": ["y"] }\n  }\n}\n`;
  const out = toggleHarnesses(nested, "enable", ["codex"]);
  assert.equal(out.text, nested.replace('  "harnesses": {\n', '  "harnesses": {\n    "enabled": ["codex"],\n'));
  assert.deepEqual(JSON.parse(out.text).other, { harnesses: { enabled: ["x"] } });
});

test("a config it cannot edit safely is refused, not rewritten", () => {
  assert.match(toggleHarnesses("{ nope", "enable", ["codex"]).error, /does not parse/);
  assert.match(toggleHarnesses(`{ "harnesses": { "enabled": "codex" } }`, "enable", ["opencode"]).error, /not an array/);
  assert.match(toggleHarnesses(`{ "harnesses": null }`, "enable", ["opencode"]).error, /not an object/);
});

test("pnpm agents:enable and agents:disable change the config and sync the copies", () => {
  // the copy's own config, never one AGENTIC_CONFIG in this process's environment names
  const env = { ...process.env };
  delete env.AGENTIC_CONFIG;
  const run = (root, ...args) => spawnSync("node", [join(root, "scripts", "agents-enable.mjs"), ...args], { encoding: "utf8", env });
  const copy = mkdtempSync(join(tmpdir(), "agents-enable-"));
  try {
    for (const dir of ["scripts", ".claude", ".agents", ".codex", ".opencode"]) {
      cpSync(join(REPO_ROOT, dir), join(copy, dir), { recursive: true, filter: (src) => !/node_modules/.test(src) });
    }
    for (const file of ["agentic.config.json", ".mcp.json", "opencode.json", ".agents-sync.json"]) cpSync(join(REPO_ROOT, file), join(copy, file));
    const cfg = join(copy, "agentic.config.json");
    const original = readFileSync(cfg, "utf8");

    const refused = run(copy, "enable", "claude");
    assert.equal(refused.status, 1);
    assert.match(refused.stderr, /Claude Code is always on/);
    assert.equal(run(copy, "toggle", "codex").status, 1);

    const off = run(copy, "disable", "--", "opencode");
    assert.equal(off.status, 0, off.stderr);
    assert.ok(!existsSync(join(copy, "opencode.json")));
    assert.ok(!existsSync(join(copy, ".opencode")));
    onlyArrayChanged(original, readFileSync(cfg, "utf8"));
    assert.match(off.stdout, /Commit agentic\.config\.json/);

    const again = run(copy, "disable", "opencode");
    assert.equal(again.status, 0);
    assert.match(again.stdout, /opencode is already off/);

    assert.equal(run(copy, "enable", "opencode").status, 0);
    assert.equal(readFileSync(cfg, "utf8"), original);
    assert.equal(readFileSync(join(copy, "opencode.json"), "utf8"), readFileSync(join(REPO_ROOT, "opencode.json"), "utf8"));
    assert.equal(spawnSync("node", [join(copy, "scripts", "agents-sync.mjs"), "--check"], { encoding: "utf8", env }).status, 0);

    writeFileSync(cfg, "{ broken");
    assert.equal(run(copy, "enable", "codex").status, 2, "a config that does not parse stops it, as every script");
  } finally {
    rmSync(copy, { recursive: true, force: true });
  }
});
