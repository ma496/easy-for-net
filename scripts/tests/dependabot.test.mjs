import { strict as assert } from "node:assert";
import { spawnSync } from "node:child_process";
import { existsSync, readFileSync } from "node:fs";
import { join, posix } from "node:path";
import { test } from "node:test";
import { REPO_ROOT } from "../lib/project-config.mjs";

const CONFIG = join(REPO_ROOT, ".github", "dependabot.yml");

/** Each ecosystem's directories in a dependabot.yml written as block lists, as this repository's is. */
function coveredBy(text) {
  const covered = new Map();
  let ecosystem = null;
  let inDirectories = false;
  for (const line of text.split(/\r?\n/)) {
    const entry = line.match(/^ {2}- package-ecosystem: ["']?([\w-]+)["']?$/);
    const item = line.match(/^ {6}- ["']?(\/[^"'\s]*)["']?$/);
    if (entry) {
      ecosystem = entry[1];
      if (!covered.has(ecosystem)) covered.set(ecosystem, new Set());
      inDirectories = false;
    } else if (/^ {4}directories:$/.test(line)) inDirectories = true;
    else if (inDirectories && item) covered.get(ecosystem).add(item[1]);
    else if (line.trim() && !line.trim().startsWith("#")) inDirectories = false;
  }
  return covered;
}

/** Which ecosystem updates a tracked file, or null. An npm project is known by its lockfile. */
function ecosystemOf(path) {
  const name = posix.basename(path);
  if (name === "pnpm-lock.yaml") return "npm";
  if (name.endsWith(".csproj")) return "nuget";
  if (/dockerfile/i.test(name) && !name.endsWith(".dockerignore")) return "docker";
  if (/^(docker-)?compose[\w.-]*\.ya?ml$/.test(name)) return "docker-compose";
  if (/^\.github\/workflows\/[^/]+\.ya?ml$/.test(path)) return "github-actions";
  return null;
}

/** The directories each ecosystem needs, as dependabot.yml writes them. */
function neededBy(paths) {
  const needed = new Map();
  for (const path of paths) {
    const ecosystem = ecosystemOf(path);
    if (!ecosystem) continue;
    const dir = posix.dirname(path);
    if (!needed.has(ecosystem)) needed.set(ecosystem, new Set());
    // Dependabot finds the workflows from the root.
    needed.get(ecosystem).add(ecosystem === "github-actions" || dir === "." ? "/" : `/${dir}`);
  }
  return needed;
}

/** What a config leaves out, and what it lists that holds nothing to update. */
function differences(needed, covered) {
  const missing = (from, to) => [...from].flatMap(([eco, dirs]) => [...dirs].filter((d) => !to.get(eco)?.has(d)).map((d) => `${eco} ${d}`)).sort();
  return { uncovered: missing(needed, covered), stale: missing(covered, needed) };
}

test("a manifest in a directory its ecosystem does not list is uncovered, an empty one is stale", () => {
  const text = "version: 2\nupdates:\n  - package-ecosystem: npm\n    directories:\n      - /web\n      - /gone\n    groups:\n      - /not-a-directory\n  - package-ecosystem: docker\n    directories:\n      # comment\n      - /docker\n";
  const covered = coveredBy(text);
  assert.deepEqual([...covered.get("npm")], ["/web", "/gone"]);
  const needed = neededBy(["web/pnpm-lock.yaml", "web/package.json", "web/Dockerfile", "docker/backup.Dockerfile", "docker-compose.prod.yml", "api/Api.csproj", ".github/workflows/ci.yml"]);
  assert.deepEqual(differences(needed, covered), {
    uncovered: ["docker /web", "docker-compose /", "github-actions /", "nuget /api"],
    stale: ["npm /gone"],
  });
});

// A project may use something else for its updates; a dependabot.yml it keeps must cover it all.
if (existsSync(CONFIG)) {
  test("dependabot.yml covers every tracked manifest, and lists no directory without one", () => {
    const listed = spawnSync("git", ["ls-files", "-z", "--cached", "--others", "--exclude-standard"], { cwd: REPO_ROOT, encoding: "utf8", maxBuffer: 64 * 1024 * 1024 });
    assert.equal(listed.status, 0, listed.stderr);
    const paths = listed.stdout.split("\0").filter((p) => p && existsSync(join(REPO_ROOT, p)));
    assert.deepEqual(differences(neededBy(paths), coveredBy(readFileSync(CONFIG, "utf8"))), { uncovered: [], stale: [] });
  });
}
