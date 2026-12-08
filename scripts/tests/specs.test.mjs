import { strict as assert } from "node:assert";
import { mkdirSync, mkdtempSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { test } from "node:test";
import { openSpecs, specStatus } from "../lib/specs.mjs";

test("the status is the Status line near the top, lowercased, and draft without one", () => {
  assert.equal(specStatus("Archive messages\nStatus: Planned\n\nWhy."), "planned");
  assert.equal(specStatus("Archive messages\r\nStatus: done\r\n"), "done");
  assert.equal(specStatus("Archive messages\n\nNo status here."), "draft");
  assert.equal(specStatus(`${"line\n".repeat(10)}Status: done`), "draft", "only the first lines count");
});

test("open specs skip done ones, README, TEMPLATE, subfolders and non-markdown", () => {
  const root = mkdtempSync(join(tmpdir(), "specs-"));
  const dir = join(root, "specs");
  mkdirSync(dir);
  writeFileSync(join(dir, "a.md"), "A\nStatus: building\n");
  writeFileSync(join(dir, "b.md"), "B\nStatus: done\n");
  writeFileSync(join(dir, "c.md"), "C\n");
  writeFileSync(join(dir, "README.md"), "readme");
  writeFileSync(join(dir, "TEMPLATE.md"), "T\nStatus: planned\n");
  writeFileSync(join(dir, "notes.txt"), "x");
  mkdirSync(join(dir, "folder.md"));
  const open = openSpecs(root).sort((x, y) => x.file.localeCompare(y.file));
  assert.deepEqual(open, [
    { file: "a.md", status: "building" },
    { file: "c.md", status: "draft" },
  ]);
});

test("a checkout without specs/ has no open specs", () => {
  assert.deepEqual(openSpecs(mkdtempSync(join(tmpdir(), "nospecs-"))), []);
});
