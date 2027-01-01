/**
 * Find the running processes that hold this checkout's API build output.
 *
 * A running API — a developer's `dotnet run`, a `dotnet watch`, an API a verify run left
 * with `--keep-stack` — keeps its assemblies under `src/backend/Source/bin/` open, and on
 * Windows that is a lock: `dotnet build`, `dotnet test` and `dotnet ef migrations add` all
 * fail with MSB3027/MSB3021 until it stops. Whatever launched it, the process holding the
 * lock is the one whose executable (the apphost) or whose argument (`dotnet <Name>.dll`) is
 * a file inside that directory, so that is the only thing matched — which also keeps the
 * match to this checkout: another checkout's API, a `dotnet test` host and the build
 * servers all live elsewhere.
 */
import { spawnSync } from "node:child_process";
import { existsSync, readdirSync, readFileSync, rmSync } from "node:fs";
import { join } from "node:path";
import { normalizeRoot } from "./api-identity.mjs";
import { IS_WINDOWS, isAlive } from "./proc.mjs";

/** The directory whose files a running API of `app` (an `apps` entry) holds open. */
export function apiBinDir(repoRoot, app = { backend: join("src", "backend") }) {
  return join(repoRoot, app.backend, "Source", "bin");
}

/** Where the separate build folders of the apps' APIs are, relative to the checkout. */
const SEPARATE_BIN = ".agent-runs/api-bin";

/** The folder the API of `app` is built into and run from while a running one holds its `apiBinDir`. */
export function separateBinDir(repoRoot, app) {
  return join(repoRoot, SEPARATE_BIN, app.name);
}

/** A path or a command line to compare: forward slashes, and lower case where the file system ignores case. */
export function comparable(text, windows = IS_WINDOWS) {
  const s = String(text ?? "").replace(/\\/g, "/");
  return windows ? s.toLowerCase() : s;
}

/** `text` as a regular expression that matches just it. */
export const escapeRegExp = (text) => text.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");

/**
 * Pick the processes running from `binDir` out of a process listing.
 *
 * @param {{ pid: number, exe?: string, commandLine?: string }[]} processes
 * @param {string} binDir
 * @param {{ windows?: boolean, selfPid?: number }} [options]
 */
export function matchApiProcesses(processes, binDir, { windows = IS_WINDOWS, selfPid = process.pid } = {}) {
  const prefix = `${comparable(binDir, windows).replace(/\/+$/, "")}/`;
  return processes.filter((p) => {
    if (!p.pid || p.pid === selfPid) return false;
    if (comparable(p.exe, windows).startsWith(prefix)) return true;
    // Quoted or not, a path inside the bin directory anywhere on the command line: the
    // apphost as argv[0] on POSIX, or `dotnet <Name>.dll` on either.
    return comparable(p.commandLine, windows).includes(prefix);
  });
}

/** The project directory a watch host of `app` (an `apps` entry) names on its command line. */
export function apiSourceDir(repoRoot, app = { backend: join("src", "backend") }) {
  return join(repoRoot, app.backend, "Source");
}

/**
 * Pick the `dotnet watch` hosts of `sourceDir` out of a process listing.
 *
 * `pnpm dev` runs the API under `dotnet watch`, and the API it starts runs from bin/ like any
 * other (matchApiProcesses finds it). Stopping only that API is not enough: the watch host sees
 * its child exit and starts it again, so the bin/ lock a build was waiting on comes straight
 * back. The host itself — `dotnet watch`, the `dotnet-watch.dll` it runs, or the shell that
 * started it — names the project directory on its command line, and that is what is matched:
 * a command line with a `watch` word or `dotnet-watch` in it and this exact directory (not a
 * sibling that merely starts with the same name, and not another checkout's).
 *
 * @param {{ pid: number, exe?: string, commandLine?: string }[]} processes
 * @param {string} sourceDir
 * @param {{ windows?: boolean, selfPid?: number }} [options]
 */
export function matchWatchHosts(processes, sourceDir, { windows = IS_WINDOWS, selfPid = process.pid } = {}) {
  const dir = comparable(sourceDir, windows).replace(/\/+$/, "");
  if (!dir) return [];
  // The directory as a whole argument: after the start, a quote, a space or `=`, and before the
  // end, a quote, a space or a slash — so `/backup/repo/…` is not `/repo/…`, nor `Source2` `Source`.
  const names = new RegExp(`(?:^|["'\\s=])${escapeRegExp(dir)}(?=$|["'\\s/])`);
  return processes.filter((p) => {
    if (!p.pid || p.pid === selfPid) return false;
    const cmd = comparable(p.commandLine, windows);
    return /(?:^|[\s"'/])(?:dotnet-)?watch(?:\.dll)?(?=$|["'\s])/.test(cmd) && names.test(cmd);
  });
}

/**
 * Whether a listed process is one that recorded itself in `.agent-runs/api-<port>.json`: a
 * `serve-api.mjs` launcher of this checkout, or an API run from an app's separate build folder
 * (`separateBinDir`). A record outlives a launcher that was killed outright, and the
 * system hands its pid to something else; a pid alone is never reason enough to stop a process.
 *
 * @param {{ pid: number, exe?: string, commandLine?: string } | undefined} p
 * @param {string} repoRoot
 * @param {{ windows?: boolean }} [options]
 */
export function isRecordedApiProcess(p, repoRoot, { windows = IS_WINDOWS } = {}) {
  if (!p?.pid) return false;
  const root = comparable(repoRoot, windows).replace(/\/+$/, "");
  if (!root) return false;
  const cmd = comparable(p.commandLine, windows);
  const escaped = escapeRegExp(root);
  if (new RegExp(`(?:^|[\\s"'])${escaped}/${escapeRegExp(SEPARATE_BIN)}/`).test(cmd)) return true;
  // The launcher by this checkout's absolute path (local-api, `pnpm dev`), or by the relative one
  // used from the checkout (`node scripts/serve-api.mjs`, `pnpm serve:api`), as a whole argument.
  // An absolute path into another directory is someone else's.
  return new RegExp(`(?:^|[\\s"'])(?:${escaped}/|\\./)?scripts/serve-api\\.mjs(?=$|["'\\s])`).test(cmd);
}

/**
 * A pid test for a recorded API: alive, and still the process that recorded itself
 * (isRecordedApiProcess). Lists the processes once, when first asked; when they cannot be listed,
 * no pid passes, so nothing is stopped on a guess.
 */
export function recordedApiAlive(repoRoot) {
  let processes = null;
  return (pid) => {
    if (!isAlive(pid)) return false;
    try {
      processes ??= listProcesses();
    } catch {
      return false;
    }
    return isRecordedApiProcess(processes.find((p) => p.pid === pid), repoRoot);
  };
}

/**
 * Every running process on the machine, as `{ pid, ppid, pgid, exe, commandLine, exiting }`. Windows has no
 * process groups, so no `pgid`. One that has exited and waits only for its parent to read its status
 * is not running, and is left out.
 */
export function listProcesses() {
  if (IS_WINDOWS) {
    const res = spawnSync(
      "powershell",
      [
        "-NoProfile",
        "-NonInteractive",
        "-Command",
        "Get-CimInstance Win32_Process | Select-Object ProcessId,ParentProcessId,ExecutablePath,CommandLine | ConvertTo-Json -Compress",
      ],
      { encoding: "utf8", windowsHide: true, maxBuffer: 64 * 1024 * 1024 },
    );
    if (res.status !== 0) throw new Error(`could not list processes: ${res.stderr || res.error?.message}`);
    const parsed = JSON.parse(res.stdout || "[]");
    return (Array.isArray(parsed) ? parsed : [parsed]).map((p) => ({
      pid: p.ProcessId,
      ppid: p.ParentProcessId,
      exe: p.ExecutablePath ?? "",
      commandLine: p.CommandLine ?? "",
      exiting: false,
    }));
  }
  const res = spawnSync("ps", ["-ww", "-eo", "pid=,ppid=,pgid=,stat=,args="], { encoding: "utf8", maxBuffer: 64 * 1024 * 1024 });
  if (res.status !== 0) throw new Error(`could not list processes: ${res.stderr || res.error?.message || `ps exited ${res.status}`}`);
  return parseProcessList(res.stdout);
}

/**
 * What `ps` printed as pid, ppid, pgid, stat and args, one process a line, as `listProcesses` gives it.
 *
 * `Z` is a process that has exited. Linux also shows it, as `Zl`, while only the first of several threads
 * has: the others still run and its ports are still held. That one is listed, as `exiting`; its command
 * line has already gone, so nothing tells what it was.
 */
export function parseProcessList(text) {
  return text
    .split("\n")
    .map((line) => line.trim().match(/^(\d+)\s+(\d+)\s+(\d+)\s+(\S+)\s*(.*)$/))
    .filter((row) => row && !(row[4].startsWith("Z") && !row[4].includes("l")))
    .map(([, pid, ppid, pgid, stat, args]) => ({
      pid: Number(pid),
      ppid: Number(ppid),
      pgid: Number(pgid),
      exe: "",
      commandLine: args,
      exiting: stat.startsWith("Z"),
    }));
}

/**
 * Every script that starts an API records it in `.agent-runs/api-<port>.json` (lib/api-freshness.mjs).
 * A record for this checkout whose process is now gone — killed outright, it never removed its
 * own — would only mislead the next run, so it is removed.
 */
export function dropDeadApiRecords(repoRoot) {
  const dir = join(repoRoot, ".agent-runs");
  if (!existsSync(dir)) return;
  for (const file of readdirSync(dir).filter((f) => /^api-\d+\.json$/.test(f))) {
    try {
      const record = JSON.parse(readFileSync(join(dir, file), "utf8"));
      if (normalizeRoot(record.repoRoot ?? "") === normalizeRoot(repoRoot) && !isAlive(record.pid)) {
        rmSync(join(dir, file), { force: true });
      }
    } catch {
      // A record that does not parse is not ours to judge.
    }
  }
}
