import { strict as assert } from "node:assert";
import { existsSync, readFileSync, readdirSync } from "node:fs";
import { join, relative } from "node:path";
import { test } from "node:test";
import { APPS, REPO_ROOT } from "../lib/project-config.mjs";

/**
 * Conventions a script can judge and no compiler does. A new one goes here (or in ESLint, or an
 * architecture test), so no agent has to remember it; CODING_STANDARDS.md keeps the judgement calls.
 */
const SKIP = new Set(["node_modules", "bin", "obj", ".next", "Migrations"]);

function* files(dir, extension) {
  if (!existsSync(dir)) return;
  for (const entry of readdirSync(dir, { withFileTypes: true })) {
    if (SKIP.has(entry.name)) continue;
    const path = join(dir, entry.name);
    if (entry.isDirectory()) yield* files(path, extension);
    else if (extension.test(entry.name)) yield path;
  }
}

const offenders = (dirs, extension, broken) =>
  dirs
    .flatMap((dir) => [...files(join(REPO_ROOT, dir), extension)])
    .map((path) => ({ path: relative(REPO_ROOT, path).replaceAll("\\", "/"), text: readFileSync(path, "utf8") }))
    .filter(broken)
    .map(({ path }) => path);

test("a C# file's using directives come before its file-scoped namespace", () => {
  const late = /^namespace\s+[\w.]+\s*;[\s\S]*?^using\s+(?:static\s+)?[\w.@]+(?:\s*=\s*[^;\n]+)?\s*;/m;
  // NamespaceRewriterTests holds C# source as text.
  assert.deepEqual(offenders([...APPS.map((a) => a.backend), "tool"], /\.cs$/, ({ path, text }) => !path.endsWith("NamespaceRewriterTests.cs") && late.test(text)), []);
});

test("one appApi: createApi is called only in store/api/_app-api.ts", () => {
  assert.deepEqual(offenders(APPS.map((a) => a.web), /\.tsx?$/, ({ path, text }) => !path.endsWith("store/api/_app-api.ts") && /\bcreateApi\s*\(/.test(text)), []);
});
