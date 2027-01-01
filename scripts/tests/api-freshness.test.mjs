import { strict as assert } from "node:assert";
import { mkdirSync, mkdtempSync, rmSync, utimesSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { test } from "node:test";
import {
  apiRecordPath,
  backendFingerprint,
  fingerprintOf,
  freshnessVerdict,
  isFingerprinted,
  isRuntimeReloaded,
  readApiRecord,
  removeApiRecord,
  writeApiRecord,
} from "../lib/api-freshness.mjs";

const APP = { name: "app", backend: "src/backend" };

/** A checkout with a backend Source tree, and a way to write a file in it at a later time. */
function fixture() {
  const root = mkdtempSync(join(tmpdir(), "api-freshness-"));
  let clock = Date.now() - 1_000_000;
  const put = (rel, text = "x") => {
    const full = join(root, rel);
    mkdirSync(dirname(full), { recursive: true });
    writeFileSync(full, text);
    // A distinct, later modification time even on a coarse-grained file system.
    clock += 5000;
    utimesSync(full, new Date(clock), new Date(clock));
  };
  put("src/backend/Source/Program.cs", "class P {}");
  put("src/backend/Source/Features/Identity/UserCreateEndpoint.cs", "class E {}");
  put("src/backend/Source/Features/Localization/Core/Resources/en.json", '{"a":"b"}');
  put("src/backend/Source/bin/Debug/Backend.dll", "dll");
  put("src/backend/Source/obj/project.assets.json", "{}");
  return { root, put, done: () => rmSync(root, { recursive: true, force: true }) };
}

test("editing a source file changes the fingerprint", (t) => {
  const f = fixture();
  t.after(f.done);
  const before = backendFingerprint(f.root, APP);
  f.put("src/backend/Source/Features/Identity/UserCreateEndpoint.cs", "class E { int x; }");
  assert.notEqual(backendFingerprint(f.root, APP), before);
});

test("adding a source file changes the fingerprint, and deleting it again restores it", (t) => {
  const f = fixture();
  t.after(f.done);
  const before = backendFingerprint(f.root, APP);
  f.put("src/backend/Source/Features/Identity/New.cs", "class N {}");
  assert.notEqual(backendFingerprint(f.root, APP), before);
  rmSync(join(f.root, "src/backend/Source/Features/Identity/New.cs"));
  assert.equal(backendFingerprint(f.root, APP), before);
});

test("build output, edited translations, files no build reads and files outside Source leave the fingerprint alone", (t) => {
  const f = fixture();
  t.after(f.done);
  const before = backendFingerprint(f.root, APP);
  f.put("src/backend/Source/bin/Debug/Backend.dll", "rebuilt");
  f.put("src/backend/Source/obj/Debug/Backend.AssemblyInfo.cs", "generated");
  f.put("src/backend/Source/Features/Localization/Core/Resources/en.json", '{"a":"c"}');
  f.put("src/backend/Source/uploads/avatar.png", "png");
  f.put("src/backend/Source/Backend.http", "GET /health");
  f.put("src/backend/Source/Features/Identity/NOTES.md", "notes");
  f.put("src/backend/Tests/UserCreateTests.cs", "class T {}");
  f.put("src/frontend/web/app/page.tsx", "export default 1");
  f.put("README.md", "docs");
  assert.equal(backendFingerprint(f.root, APP), before);
});

test("a translation file added or removed changes the fingerprint: the API serves the languages it started with", (t) => {
  const f = fixture();
  t.after(f.done);
  const before = backendFingerprint(f.root, APP);
  f.put("src/backend/Source/Features/Localization/Core/Resources/de.json", '{"a":"b"}');
  assert.notEqual(backendFingerprint(f.root, APP), before);
  rmSync(join(f.root, "src/backend/Source/Features/Localization/Core/Resources/de.json"));
  assert.equal(backendFingerprint(f.root, APP), before);
});

test("which paths count toward the fingerprint", () => {
  assert.equal(isFingerprinted("Program.cs"), true);
  assert.equal(isFingerprinted("Backend.csproj"), true);
  assert.equal(isFingerprinted("Features/Localization/Core/LocalizationResourceStore.cs"), true);
  assert.equal(isFingerprinted("appsettings.Development.json"), true);
  assert.equal(isFingerprinted("Features\\Identity\\User.cs"), true);
  assert.equal(isFingerprinted("Features/Localization/Core/Resources/en.json"), true, "counted, by name only");
  assert.equal(isRuntimeReloaded("Features/Localization/Core/Resources/en.json"), true);
  assert.equal(isRuntimeReloaded("Features/Localization/Core/LocalizationService.cs"), false);
  assert.equal(isFingerprinted("Backend.http"), false);
  assert.equal(isFingerprinted("README.md"), false);
  assert.equal(isFingerprinted("bin/Debug/net10.0/Backend.dll"), false);
  assert.equal(isFingerprinted("obj/project.assets.json"), false);
  assert.equal(isFingerprinted(".vs/state.json"), false);
  assert.equal(isFingerprinted(""), false);
});

test("the fingerprint does not depend on the order files are listed in, only on what they are", () => {
  const a = { path: "a.cs", size: 1, mtimeMs: 10 };
  const b = { path: "b.cs", size: 2, mtimeMs: 20 };
  assert.equal(fingerprintOf([a, b]), fingerprintOf([b, a]));
  assert.notEqual(fingerprintOf([a, b]), fingerprintOf([a, { ...b, size: 3 }]));
  assert.notEqual(fingerprintOf([a, b]), fingerprintOf([a, { ...b, mtimeMs: 21 }]));
  assert.notEqual(fingerprintOf([a, b]), fingerprintOf([a, { ...b, path: "c.cs" }]));
});

test("a record round-trips, and is removed only by the process it names", (t) => {
  const f = fixture();
  t.after(f.done);
  const record = { pid: 4242, port: 5123, app: "app", repoRoot: f.root, watch: true, fingerprint: "abc", startedAt: "2026-01-01T00:00:00Z" };
  writeApiRecord(f.root, record);
  assert.equal(apiRecordPath(f.root, 5123), join(f.root, ".agent-runs", "api-5123.json"));
  assert.deepEqual(readApiRecord(f.root, 5123), record);
  removeApiRecord(f.root, 5123, 9999);
  assert.deepEqual(readApiRecord(f.root, 5123), record, "the record of the process now on the port survives an earlier one exiting");
  removeApiRecord(f.root, 5123, 4242);
  assert.equal(readApiRecord(f.root, 5123), null);
  assert.equal(readApiRecord(f.root, 5124), null);
});

test("a record that does not parse reads as none", (t) => {
  const f = fixture();
  t.after(f.done);
  mkdirSync(join(f.root, ".agent-runs"), { recursive: true });
  writeFileSync(apiRecordPath(f.root, 5000), "{ half");
  assert.equal(readApiRecord(f.root, 5000), null);
});

test("freshness: a live API started on the current source is fresh", () => {
  assert.equal(freshnessVerdict({ pid: 1, fingerprint: "now" }, "now", () => true).verdict, "fresh");
});

test("freshness: a live API started on older source is stale", () => {
  const v = freshnessVerdict({ pid: 1, fingerprint: "then", startedAt: "2026-01-01T00:00:00Z" }, "now", () => true);
  assert.equal(v.verdict, "stale");
  assert.match(v.reason, /changed after it started/);
});

test("freshness: no record, a dead process or no fingerprint proves nothing", () => {
  assert.equal(freshnessVerdict(null, "now", () => true).verdict, "unknown");
  assert.equal(freshnessVerdict({ pid: 1, fingerprint: "now" }, "now", () => false).verdict, "unknown");
  assert.equal(freshnessVerdict({ pid: "1", fingerprint: "now" }, "now", () => true).verdict, "unknown");
  assert.equal(freshnessVerdict({ pid: 1 }, "now", () => true).verdict, "unknown");
});

test("freshness: the live API of another app is not the wanted one, whatever its source", () => {
  const record = { pid: 1, app: "one", fingerprint: "now" };
  assert.equal(freshnessVerdict(record, "now", () => true, "one").verdict, "fresh");
  assert.equal(freshnessVerdict(record, "now", () => true, "two").verdict, "unknown");
  assert.equal(freshnessVerdict(record, "later", () => true, "two").verdict, "unknown");
});
