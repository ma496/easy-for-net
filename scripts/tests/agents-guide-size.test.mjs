import { strict as assert } from "node:assert";
import { readdirSync, statSync } from "node:fs";
import { join, relative } from "node:path";
import { test } from "node:test";
import { CODEX_DOC_MAX_BYTES, REPO_ROOT } from "../lib/project-config.mjs";

/**
 * Codex reads the AGENTS.md of every directory from the repository root down to the one it
 * starts in, joins them, and silently drops whatever passes `project_doc_max_bytes`. The guides
 * must therefore fit, together, along every such chain. The largest chains end at a directory
 * that has a guide of its own, so those are the ones measured.
 */

/** Directories never searched for a guide: dependencies, build output, run records. */
const SKIP = new Set([".git", "node_modules", "bin", "obj", ".next", ".agent-runs", ".playwright-mcp", ".tasks", "coverage", "dist"]);

/**
 * For each directory holding a guide, the bytes Codex would combine when started there.
 *
 * @param {Array<{ dir: string, bytes: number }>} guides  each guide's directory ("" for the
 *   root, forward slashes) and size
 * @returns {Array<{ dir: string, bytes: number, chain: string[] }>}
 */
export function combinedGuideSizes(guides) {
  const sizeOf = new Map(guides.map((g) => [g.dir, g.bytes]));
  return guides.map(({ dir }) => {
    const parts = dir ? dir.split("/") : [];
    const chain = [""];
    for (let i = 1; i <= parts.length; i++) chain.push(parts.slice(0, i).join("/"));
    const present = chain.filter((d) => sizeOf.has(d));
    return { dir, bytes: present.reduce((sum, d) => sum + sizeOf.get(d), 0), chain: present };
  });
}

function findGuides(root) {
  const found = [];
  const walk = (dir) => {
    for (const entry of readdirSync(dir)) {
      if (SKIP.has(entry)) continue;
      const full = join(dir, entry);
      const stat = statSync(full, { throwIfNoEntry: false });
      if (stat?.isDirectory()) walk(full);
      else if (entry === "AGENTS.md") {
        found.push({ dir: relative(root, dir).replace(/\\/g, "/"), bytes: stat.size });
      }
    }
  };
  walk(root);
  return found;
}

test("a chain of guides is summed from the root down", () => {
  const sizes = combinedGuideSizes([
    { dir: "", bytes: 100 },
    { dir: "scripts", bytes: 20 },
    { dir: "src/app/web", bytes: 5 },
  ]);
  assert.deepEqual(
    sizes.map((s) => [s.dir, s.bytes]),
    [
      ["", 100],
      ["scripts", 120],
      ["src/app/web", 105],
    ],
  );
});

test("a guide padded past the cap is reported", () => {
  const over = combinedGuideSizes([{ dir: "", bytes: CODEX_DOC_MAX_BYTES + 1 }]).filter((s) => s.bytes > CODEX_DOC_MAX_BYTES);
  assert.equal(over.length, 1);
});

test("every chain of this repository's AGENTS.md files fits Codex's configured cap", () => {
  const over = combinedGuideSizes(findGuides(REPO_ROOT)).filter((s) => s.bytes > CODEX_DOC_MAX_BYTES);
  assert.deepEqual(
    over.map((s) => `${s.chain.map((d) => `${d || "."}/AGENTS.md`).join(" + ")} = ${s.bytes} bytes`),
    [],
    `Codex would drop what passes harnesses.codex.projectDocMaxBytes (${CODEX_DOC_MAX_BYTES}). Trim the guide, ` +
      "moving detail a skill already covers into that skill, rather than raising the cap.",
  );
});
