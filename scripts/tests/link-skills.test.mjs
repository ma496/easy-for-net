import { strict as assert } from "node:assert";
import { existsSync, mkdirSync, mkdtempSync, rmSync, symlinkSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { test } from "node:test";
import { linkSkills } from "../link-skills.mjs";

function inProject(body) {
  const root = mkdtempSync(join(tmpdir(), "link-skills-"));
  try {
    mkdirSync(join(root, ".agents", "skills", "a"), { recursive: true });
    writeFileSync(join(root, ".agents", "skills", "a", "SKILL.md"), "a");
    body(root, join(root, ".claude", "skills"));
  } finally {
    rmSync(root, { recursive: true, force: true });
  }
}

test("links once, then leaves the link alone", () =>
  inProject((root, link) => {
    assert.equal(linkSkills(root), "linked");
    assert.ok(existsSync(join(link, "a", "SKILL.md")));
    assert.equal(linkSkills(root), "kept");
  }));

test("replaces a broken link and an empty folder", () =>
  inProject((root, link) => {
    mkdirSync(link, { recursive: true });
    assert.equal(linkSkills(root), "linked");
    rmSync(link, { recursive: true });
    symlinkSync(join(root, "gone"), link, "junction");
    assert.equal(linkSkills(root), "linked");
    assert.ok(existsSync(join(link, "a", "SKILL.md")));
  }));

test("never touches a real folder that holds something", () =>
  inProject((root, link) => {
    mkdirSync(join(link, "mine"), { recursive: true });
    assert.throws(() => linkSkills(root), /real folder/);
    assert.ok(existsSync(join(link, "mine")));
  }));
