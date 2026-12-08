/**
 * The specs in `specs/` and where each one stands — read by the session banner and the
 * status line, so both agree on what is still open.
 *
 * A spec is a top-level `specs/*.md` other than README.md and TEMPLATE.md. Its status is the
 * `Status:` line near the top (`draft`, `planned`, `building`, `done`); a spec without one is
 * a draft. Pure apart from reading the folder, and never throws: an unreadable entry is skipped.
 */
import { readdirSync, readFileSync } from "node:fs";
import { join } from "node:path";

const NOT_SPECS = new Set(["README.md", "TEMPLATE.md"]);

/** The status a spec's text declares in its first lines, lowercased; `draft` when none. */
export function specStatus(text) {
  const head = String(text ?? "").split(/\r?\n/).slice(0, 8).join("\n");
  return /^Status:\s*(\w+)/im.exec(head)?.[1]?.toLowerCase() ?? "draft";
}

/** Every spec whose status is not `done`, as `{ file, status }`. */
export function openSpecs(root) {
  let entries;
  try {
    entries = readdirSync(join(root, "specs"), { withFileTypes: true });
  } catch {
    return [];
  }
  const open = [];
  for (const entry of entries) {
    if (!entry.isFile() || !entry.name.endsWith(".md") || NOT_SPECS.has(entry.name)) continue;
    try {
      const status = specStatus(readFileSync(join(root, "specs", entry.name), "utf8"));
      if (status !== "done") open.push({ file: entry.name, status });
    } catch {
      /* unreadable: not counted */
    }
  }
  return open;
}
