import { strict as assert } from "node:assert";
import { existsSync, readdirSync, readFileSync } from "node:fs";
import { join, relative } from "node:path";
import { test } from "node:test";
import { REPO_ROOT } from "../lib/project-config.mjs";

const GITHUB = join(REPO_ROOT, ".github");

/**
 * The lines of a workflow with a `uses` key that is not pinned. A tag can be moved to other code after
 * it was reviewed, so an action is named by its full commit SHA, with the version it is in a comment,
 * which Dependabot keeps in step. An action inside this repository (`./…`) has no version to pin; its
 * own steps are read too. Any other spelling, a flow-style step included, counts as unpinned.
 */
const PINNED = /^\s*(?:- )?uses: (?:\.\/[\w./-]+|[\w.-]+\/[\w./-]+@[0-9a-f]{40} # v\d+(?:\.\d+)*)$/;
function unpinned(text) {
  return text
    .split(/\r?\n/)
    .filter((line) => !/^\s*#/.test(line) && /(?:^|[\s{,[])["']?uses["']?\s*:/.test(line) && !PINNED.test(line))
    .map((line) => line.trim());
}

/** Every YAML file below a directory, or none when it does not exist. */
function yamlUnder(dir) {
  if (!existsSync(dir)) return [];
  return readdirSync(dir, { recursive: true }).filter((f) => /\.ya?ml$/.test(f)).map((f) => join(dir, f));
}

test("only a full commit SHA with its version in a comment counts as pinned", () => {
  const sha = "3d3c42e5aac5ba805825da76410c181273ba90b1";
  for (const ok of [`      - uses: actions/checkout@${sha} # v7.0.1`, `        uses: a/b/sub@${sha} # v1`, "      - uses: ./.github/actions/x", "      - run: echo uses"]) {
    assert.deepEqual(unpinned(ok), [], ok);
  }
  for (const bad of ["actions/checkout@v7", "actions/checkout@main", `actions/checkout@${sha.slice(0, 12)} # v7.0.1`, `actions/checkout@${sha}`, "docker://alpine:3"]) {
    assert.equal(unpinned(`      - uses: ${bad}`).length, 1, bad);
    assert.equal(unpinned(`      - "uses": ${bad}`).length, 1, bad);
    assert.equal(unpinned(`      - { name: x, uses: ${bad} }`).length, 1, bad);
    assert.equal(unpinned(`    steps: [{uses: ${bad}}]`).length, 1, bad);
  }
  for (const comment of ["uses: ./x", `uses: a/b@${sha} # v1`]) {
    assert.equal(unpinned(`      - uses: a/b@main # ${comment}`).length, 1, comment);
  }
});

// A project may remove its workflows; the ones it has, and its local actions, are held to the rule.
for (const file of [...yamlUnder(join(GITHUB, "workflows")), ...yamlUnder(join(GITHUB, "actions"))]) {
  test(`${relative(GITHUB, file).replace(/\\/g, "/")} pins every action to a commit`, () => {
    assert.deepEqual(unpinned(readFileSync(file, "utf8")), []);
  });
}
