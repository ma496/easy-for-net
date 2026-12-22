import { strict as assert } from "node:assert";
import { test } from "node:test";
import { spawnSync } from "node:child_process";
import { mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { selectGateSteps } from "../lib/gate-scope.mjs";
import { APPS, REPO_ROOT } from "../lib/project-config.mjs";

const steps = [
  { name: "api build", watches: [/^src\/backend\//] },
  { name: "web lint", watches: [/^src\/frontend\/web\//] },
  { name: "web tests", watches: [/^src\/frontend\/web\//, /^src\/backend\/Source\/Resources\//] },
  { name: "engine tests", watches: [/^scripts\//] },
];
const inert = [/\.md$/, /^\.agent-runs\//];
const names = (r) => r.steps.map((s) => s.name);

test("a backend-only change runs only the steps that watch the backend", () => {
  const r = selectGateSteps(steps, ["src/backend/Source/Thing.cs"], { inert });
  assert.equal(r.full, false);
  assert.deepEqual(names(r), ["api build"]);
});

test("a file two areas read runs both of their steps", () => {
  const r = selectGateSteps(steps, ["src/backend/Source/Resources/en.json"], { inert });
  assert.deepEqual(names(r), ["api build", "web tests"]);
});

test("a documentation-only change runs no step at all", () => {
  const r = selectGateSteps(steps, ["docs/guide.md", ".agent-runs/api-5000.json"], { inert });
  assert.deepEqual(names(r), []);
  assert.equal(r.full, false);
});

test("a path no step watches and nothing declares inert runs every step", () => {
  const r = selectGateSteps(steps, ["src/backend/Source/Thing.cs", "global.json"], { inert });
  assert.equal(r.full, true);
  assert.deepEqual(r.unknown, ["global.json"]);
  assert.deepEqual(names(r), names({ steps }));
});

test("no changed paths runs every step rather than none", () => {
  assert.equal(selectGateSteps(steps, [], { inert }).full, true);
  assert.equal(selectGateSteps(steps, undefined, { inert }).full, true);
});

test("a step without watches runs whenever anything runs, and Windows separators still match", () => {
  const withAlways = [...steps, { name: "always" }];
  const r = selectGateSteps(withAlways, ["scripts\\lib\\x.mjs"], { inert });
  assert.deepEqual(names(r), ["engine tests", "always"]);
});

/** The steps the real gate plans for one changed path. */
function planFor(path) {
  const dir = mkdtempSync(join(tmpdir(), "gate-plan-"));
  try {
    const list = join(dir, "changed");
    writeFileSync(list, path);
    const env = { ...process.env, GATE_CHANGED_PATHS_FILE: list };
    delete env.GATE_FULL;
    const res = spawnSync(process.execPath, ["scripts/gate.mjs", "--changed", "--plan"], { cwd: REPO_ROOT, env, encoding: "utf8" });
    assert.equal(res.status, 0, res.stderr);
    return res.stdout;
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
}

test("a manifest in an app also runs the engine tests, and one outside every app still runs every step", () => {
  for (const app of APPS) {
    for (const path of [`${app.backend}/Worker/Worker.csproj`, `${app.backend}/Dockerfile`, `${app.web}/pnpm-lock.yaml`]) {
      const plan = planFor(path);
      assert.match(plan, /would run: engine tests/, path);
      assert.doesNotMatch(plan, /every step runs/, path);
    }
  }
  for (const path of ["elsewhere/Worker.csproj", "elsewhere/Dockerfile", "elsewhere/pnpm-lock.yaml"]) {
    assert.match(planFor(path), /watched by no step, so every step runs/, path);
  }
});
