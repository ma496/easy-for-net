#!/usr/bin/env node
/**
 * Stop the whole of this checkout's running app: the API, the web app and the dev proxy.
 *
 *   pnpm stop                          # stop everything of this checkout that runs
 *   pnpm stop --list                   # say what would be stopped, stop nothing
 *
 * What it reaches:
 *
 *   - `pnpm dev` (scripts/dev.mjs, any of --api-only / --web-only) with everything it started,
 *     found through the record it keeps while it runs (`.agent-runs/dev-run-<pid>.json`): pnpm
 *     starts it by a relative path, so its command line does not name this checkout.
 *   - A dev proxy, `serve-api.mjs` or `next dev` of this checkout's web app, however started.
 *   - Any API running from an app's `Source/bin/`, and the `dotnet watch` host of an app's
 *     project, which would otherwise start its API again (the matches `stop-api.mjs` uses).
 *   - The browser-check stack (`stack.mjs down`), when `.agent-runs/stack.json` records one.
 *
 * Only processes whose command line names this checkout are touched; another checkout's app, a
 * `next build` and the containers (PostgreSQL, Redis) are left alone.
 *
 * Prints `stop-app: stopped N process(es).` when anything was stopped, and exits 1 when something
 * survived being stopped (`stop-app: still running: <pids>`), since a surviving API's bin/ lock
 * fails the next build and it keeps serving the old code. It exits 1 too when `stack down` does,
 * and passes on what that left running.
 */
import { existsSync, readdirSync, readFileSync, rmSync } from "node:fs";
import { join } from "node:path";
import { apiBinDir, apiSourceDir, dropDeadApiRecords, listProcesses, matchApiProcesses, matchWatchHosts } from "./lib/api-process.mjs";
import { DEV_RUN_DIR, DEV_RUN_RECORD, STACK_RECORD, isAppProcessOf } from "./lib/dev-stack.mjs";
import { processesOrNone, stopTrees, waitForExit } from "./lib/local-api.mjs";
import { isAlive, killTree, runSync } from "./lib/proc.mjs";
import { APPS, REPO_ROOT } from "./lib/project-config.mjs";

const LIST_ONLY = process.argv.includes("--list") || process.argv.includes("--help");

/** How long `pnpm dev` is left to stop everything itself before it is stopped like the rest. */
const DEV_STOP_SECONDS = 10;

const devRuns = liveDevRuns();
const stackRecorded = existsSync(join(REPO_ROOT, STACK_RECORD));

/** pid → what it is, every process to stop, each once. */
const targets = new Map();
let listed = false;
let processes = [];
try {
  processes = listProcesses();
  listed = true;
  // A record is taken at its word only when its pid is still a dev launcher: a launcher that
  // crashed leaves its record behind, and the pid may since belong to something else entirely.
  for (const run of devRuns) {
    const p = processes.find((q) => q.pid === run.pid);
    if (p && /scripts[\\/]dev\.mjs/i.test(p.commandLine)) targets.set(run.pid, `pnpm dev (${run.app ?? "app"})`);
  }
  const webDirs = APPS.map((app) => app.web);
  for (const p of processes) {
    if (isAppProcessOf(p, { root: REPO_ROOT, webDirs, selfPids: [process.pid, process.ppid] })) {
      if (!targets.has(p.pid)) targets.set(p.pid, (p.commandLine || p.exe).slice(0, 200));
    }
  }
  // A watch host before the API it supervises, so it is gone before it can start that API again.
  const hosts = APPS.flatMap((app) => matchWatchHosts(processes, apiSourceDir(REPO_ROOT, app)));
  for (const p of [...hosts, ...APPS.flatMap((app) => matchApiProcesses(processes, apiBinDir(REPO_ROOT, app)))]) {
    if (!targets.has(p.pid)) targets.set(p.pid, (p.commandLine || p.exe).slice(0, 200));
  }
} catch (err) {
  console.log(`stop-app: ${err.message}; so nothing can be proven to be this checkout's.`);
}

for (const [pid, what] of targets) console.log(`stop-app: ${LIST_ONLY ? "would stop" : "stopping"} pid ${pid} — ${what}`);
if (LIST_ONLY) {
  if (stackRecorded) console.log("stop-app: would stop the browser-check stack (`pnpm stack down`).");
  if (!targets.size && !stackRecorded) console.log("stop-app: nothing of this checkout is running.");
  process.exit(0);
}

let stackFailed = false;
// `pnpm dev` stops what it started by itself, which takes 5 seconds when `dotnet watch` has to be forced.
const launchers = devRuns.map((run) => run.pid).filter((pid) => targets.has(pid));
for (const pid of launchers) killTree(pid);
await waitForExit(launchers, DEV_STOP_SECONDS);
if (launchers.length > 0) {
  // Time has passed: what has gone since is not stopped by its pid, which may be another program's by now.
  const now = processesOrNone();
  processes = processes.filter((p) => now.some((q) => q.pid === p.pid && q.commandLine === p.commandLine));
}
// What is left is told to stop, and forced after 5 seconds when it ignores that.
const survivors = await stopTrees(processes.map((p) => p.pid).filter((pid) => targets.has(pid)), { processes });
let stopped = [...targets.keys()].filter((pid) => !survivors.includes(pid)).length;

if (stackRecorded) {
  const stack = runSync("node", [join(REPO_ROOT, "scripts", "stack.mjs"), "down"], { cwd: REPO_ROOT, encoding: "utf8", stdio: "pipe" });
  // `stack down` prints one `stack: stopped <name> (pid N).` line per process it had recorded;
  // one already stopped above is not counted twice.
  for (const [, pid] of `${stack.stdout ?? ""}`.matchAll(/stopped \S+ \(pid (\d+)\)/g)) {
    if (!targets.has(Number(pid))) stopped++;
  }
  stackFailed = stack.status !== 0;
  // What it says of a process it left running is the user's to act on.
  for (const line of `${stack.stdout ?? ""}${stack.stderr ?? ""}`.split(/\r?\n/)) {
    if (line && !/^stack: (?:stopped \S+ \(pid \d+\)|.* was no longer running)\.$/.test(line)) console.log(line);
  }
}

// A launcher killed outright never removes its own record; nor does one whose pid was reused.
for (const run of devRuns) if (!isAlive(run.pid) || (listed && !targets.has(run.pid))) rmSync(run.file, { force: true });
dropDeadApiRecords(REPO_ROOT);

if (stopped) console.log(`stop-app: stopped ${stopped} process(es).`);
if (survivors.length) {
  console.log(`stop-app: still running: ${survivors.join(", ")}. Stop it by hand (\`pnpm stop\`) before building.`);
  process.exit(1);
}
if (stackFailed) {
  console.log("stop-app: the browser-check stack was not fully stopped.");
  process.exit(1);
}
if (!stopped) console.log("stop-app: nothing of this checkout was running.");

/** The `pnpm dev` launchers of this checkout that recorded themselves and are still alive. */
function liveDevRuns() {
  const dir = join(REPO_ROOT, DEV_RUN_DIR);
  if (!existsSync(dir)) return [];
  const runs = [];
  for (const name of readdirSync(dir).filter((f) => DEV_RUN_RECORD.test(f))) {
    const file = join(dir, name);
    try {
      const record = JSON.parse(readFileSync(file, "utf8"));
      if (Number.isInteger(record.pid) && isAlive(record.pid)) runs.push({ ...record, file });
      else rmSync(file, { force: true });
    } catch {
      // Half-written or unreadable: leave it for the launcher that owns it.
    }
  }
  return runs;
}
