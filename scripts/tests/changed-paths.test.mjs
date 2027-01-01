import { strict as assert } from "node:assert";
import { spawnSync } from "node:child_process";
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { test } from "node:test";
import { appsTouched, parsePorcelainZ, workingTreePaths } from "../lib/changed-paths.mjs";

test("modified, added and untracked entries each yield their path", () => {
  const out = " M src/a.ts\0A  src/b.ts\0?? src/c d.ts\0";
  assert.deepEqual(parsePorcelainZ(out), ["src/a.ts", "src/b.ts", "src/c d.ts"]);
});

test("a rename yields its new path, and its old one only when asked", () => {
  const out = "R  src/new.ts\0src/old.ts\0 M src/x.ts\0";
  assert.deepEqual(parsePorcelainZ(out), ["src/new.ts", "src/x.ts"]);
  assert.deepEqual(parsePorcelainZ(out, { includeRenamedFrom: true }), ["src/new.ts", "src/old.ts", "src/x.ts"]);
});

test("empty or missing output is no paths", () => {
  assert.deepEqual(parsePorcelainZ(""), []);
  assert.deepEqual(parsePorcelainZ(undefined), []);
});

test("a new directory is listed file by file, so path rules can match what is inside it", () => {
  const dir = mkdtempSync(join(tmpdir(), "changed-paths-"));
  try {
    const git = (...args) => spawnSync("git", args, { cwd: dir, encoding: "utf8" });
    git("init", "-q");
    git("config", "user.email", "t@example.com");
    git("config", "user.name", "t");
    writeFileSync(join(dir, "keep.txt"), "x");
    git("add", "keep.txt");
    git("commit", "-qm", "init");
    mkdirSync(join(dir, "app", "reports", "_components"), { recursive: true });
    writeFileSync(join(dir, "app", "reports", "page.tsx"), "x");
    writeFileSync(join(dir, "app", "reports", "_components", "table.tsx"), "x");
    assert.deepEqual(workingTreePaths(dir).sort(), [
      "app/reports/_components/table.tsx",
      "app/reports/page.tsx",
    ]);
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});


test("a path counts for the app that holds it, and for every app when none does", () => {
  const apps = [
    { name: "one", backend: "src/one/backend", web: "src/one/web" },
    { name: "two", backend: "./src/two/backend/", web: "src/two/web" },
  ];
  const names = (...paths) => appsTouched(paths, apps).map((a) => a.name);
  assert.deepEqual(names("src/two/backend/Source/A.cs"), ["two"]);
  assert.deepEqual(names("src/two/web/page.tsx", "src/one/backend/Source/A.cs"), ["one", "two"]);
  assert.deepEqual(names("src/one/backend-old/A.cs"), ["one", "two"]);
  assert.deepEqual(names("Directory.Build.props"), ["one", "two"]);
  assert.deepEqual(names(), []);
});
