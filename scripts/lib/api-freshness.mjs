/**
 * Is that running API serving the code that is in the tree now?
 *
 * Nothing stops the app after a backend edit: `pnpm dev` runs the API under
 * `dotnet watch`, and an API a verify run or a browser-check stack started keeps running on the
 * build it started with. An API that answers `/health` as this checkout (api-identity.mjs) can
 * therefore still be serving code the tree has since moved past, and a live check run against it
 * would pass on behaviour that no longer exists.
 *
 * So every script that starts an API records it — `.agent-runs/api-<port>.json`, with its pid,
 * its port and a fingerprint of the backend source it was started on — and every script that
 * would adopt an already-running API compares that fingerprint with the source as it is now.
 * A mismatch is stale: the adopter stops it and starts its own. An API with no record (started
 * by hand) cannot prove anything, so it is never adopted either.
 *
 * The fingerprint is a hash of each source file's path, size and modification time — the files a
 * build reads (`.cs`, `.csproj`, `.json`, `.props`, `.targets`, `.resx`), so a `.http` or `.md`
 * saved beside them does not make a current API look stale. Build output (`bin/`, `obj/`), uploads,
 * dot-directories and `node_modules` are not source. The shipped translation files count by name
 * only: in Development, which is how every script starts the API, their contents are re-read from
 * disk while it runs, but its languages are the ones it started with, so adding or removing one
 * does make it stale.
 *
 * The pure parts — the hash and the verdict — take their inputs as arguments, so they are
 * unit-tested without a file system; the rest is small I/O around them.
 */
import { createHash } from "node:crypto";
import { existsSync, mkdirSync, readdirSync, readFileSync, rmSync, statSync, writeFileSync } from "node:fs";
import { join, relative } from "node:path";

/** Where the records live, relative to the checkout (git-ignored). */
export const API_RECORD_DIR = ".agent-runs";

/** The record of the API started on `port`. */
export function apiRecordPath(repoRoot, port) {
  return join(repoRoot, API_RECORD_DIR, `api-${port}.json`);
}

/** Directory names under a backend's `Source` that are never source. */
const SKIPPED_DIRS = new Set(["bin", "obj", "uploads", "node_modules", "logs"]);

/** The file types a build of the API reads. */
const BUILD_INPUT = /\.(?:cs|csproj|json|props|targets|resx)$/i;

/**
 * Paths under `Source` (forward slashes) whose contents the Development host reloads from disk
 * while it runs — the translation files. Only their names count toward the fingerprint.
 */
const RUNTIME_RELOADED = [/^Features\/Localization\/Core\/Resources\//i];

/** Whether a path relative to `Source` is one whose contents the running API reloads by itself. */
export function isRuntimeReloaded(rel) {
  const path = String(rel ?? "").replace(/\\/g, "/");
  return RUNTIME_RELOADED.some((re) => re.test(path));
}

/**
 * Whether a path relative to `Source` (forward slashes) counts toward the fingerprint.
 * @param {string} rel
 */
export function isFingerprinted(rel) {
  const path = String(rel ?? "").replace(/\\/g, "/");
  if (!path) return false;
  const segments = path.split("/");
  if (segments.slice(0, -1).some((s) => SKIPPED_DIRS.has(s.toLowerCase()) || s.startsWith("."))) return false;
  if (segments.at(-1).startsWith(".")) return false;
  return BUILD_INPUT.test(path);
}

/**
 * The hash of a list of source files. Order-independent: the entries are sorted by path first.
 * @param {{ path: string, size: number, mtimeMs: number }[]} entries
 */
export function fingerprintOf(entries) {
  const hash = createHash("sha256");
  for (const e of [...entries].sort((a, b) => (a.path < b.path ? -1 : a.path > b.path ? 1 : 0))) {
    hash.update(`${e.path}|${e.size}|${Math.trunc(e.mtimeMs)}\n`);
  }
  return hash.digest("hex");
}

/** Every fingerprinted file under `sourceDir`, as `{ path, size, mtimeMs }` with `path` relative to it. */
export function listSourceFiles(sourceDir) {
  const out = [];
  const walk = (dir) => {
    let entries;
    try {
      entries = readdirSync(dir, { withFileTypes: true });
    } catch {
      return;
    }
    for (const entry of entries) {
      const full = join(dir, entry.name);
      const rel = relative(sourceDir, full).replace(/\\/g, "/");
      if (entry.isDirectory()) {
        if (SKIPPED_DIRS.has(entry.name.toLowerCase()) || entry.name.startsWith(".")) continue;
        walk(full);
      } else if (entry.isFile() && isFingerprinted(rel)) {
        try {
          // A reloaded file is there or not; what it says is the running API's to pick up.
          if (isRuntimeReloaded(rel)) out.push({ path: rel, size: 0, mtimeMs: 0 });
          else {
            const st = statSync(full);
            out.push({ path: rel, size: st.size, mtimeMs: st.mtimeMs });
          }
        } catch {
          // Deleted between the listing and the stat: it is not part of the tree any more.
        }
      }
    }
  };
  walk(sourceDir);
  return out;
}

/** The fingerprint of an app's backend source (`<root>/<app.backend>/Source`). */
export function backendFingerprint(repoRoot, app) {
  return fingerprintOf(listSourceFiles(join(repoRoot, app.backend, "Source")));
}

/** Write the record of an API this process started. */
export function writeApiRecord(repoRoot, record) {
  mkdirSync(join(repoRoot, API_RECORD_DIR), { recursive: true });
  writeFileSync(apiRecordPath(repoRoot, record.port), `${JSON.stringify(record, null, 2)}\n`);
}

/** The parsed record for `port`, or null when there is none or it does not parse. */
export function readApiRecord(repoRoot, port) {
  const path = apiRecordPath(repoRoot, port);
  if (!existsSync(path)) return null;
  try {
    return JSON.parse(readFileSync(path, "utf8"));
  } catch {
    return null;
  }
}

/**
 * Remove the record for `port` — only when it still names `pid`, if one is given, so a process
 * that exits late cannot remove the record of the one that replaced it on the same port.
 */
export function removeApiRecord(repoRoot, port, pid) {
  const record = readApiRecord(repoRoot, port);
  if (pid !== undefined && record && record.pid !== pid) return;
  rmSync(apiRecordPath(repoRoot, port), { force: true });
}

/** That a recorded API is another app's than `app`, the name of the one wanted. */
export const otherAppReason = (record, app) => `it is the API of ${record.app ?? "an app its record does not name"}, not of ${app}`;

/**
 * Whether the API recorded for a port is serving the current source.
 *
 * - `fresh`: a record exists, its process is alive, and its fingerprint is the current one.
 * - `stale`: a record exists and its process is alive, but the source has changed since it
 *   started — the caller stops it (the record names the pid) and starts its own.
 * - `unknown`: no usable record, or its process is gone — nothing proves what it serves, so it
 *   is not adopted; there is also nothing recorded to stop. So is a live API of another app than
 *   `app`, when one is given: it is not the caller's to adopt or to stop.
 *
 * @param {unknown} record                 the parsed record, or null
 * @param {string} currentFingerprint
 * @param {(pid: number) => boolean} isAlive
 * @param {string} [app]                   the name of the app wanted
 * @returns {{ verdict: "fresh" | "stale" | "unknown", reason: string }}
 */
export function freshnessVerdict(record, currentFingerprint, isAlive, app) {
  if (!record || typeof record !== "object") {
    return { verdict: "unknown", reason: "no record says which source it was started on (started by hand?)" };
  }
  if (!Number.isInteger(record.pid) || !isAlive(record.pid)) {
    return { verdict: "unknown", reason: "the recorded process is no longer running" };
  }
  if (app && record.app !== app) {
    return { verdict: "unknown", reason: otherAppReason(record, app) };
  }
  if (typeof record.fingerprint !== "string" || !record.fingerprint) {
    return { verdict: "unknown", reason: "its record carries no source fingerprint" };
  }
  if (record.fingerprint !== currentFingerprint) {
    return {
      verdict: "stale",
      reason: `the backend source changed after it started${record.startedAt ? ` (${record.startedAt})` : ""}`,
    };
  }
  return { verdict: "fresh", reason: "it was started on the current backend source" };
}
