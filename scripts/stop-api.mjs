#!/usr/bin/env node
/**
 * Stop this checkout's running API, so a backend build can overwrite its output.
 *
 *   pnpm stop:api                 # stop it, if one is running
 *   pnpm stop:api --list          # say what would be stopped, stop nothing
 *
 * A running API holds its `Source/bin/` (under each app's backend in agentic.config.json) open, and on Windows `dotnet build`,
 * `dotnet test` and `dotnet ef migrations add` then fail with MSB3027/MSB3021. The gate calls
 * this before its build step, and the backend agents before every build they run. Only
 * processes running from this checkout's bin directory are touched (see lib/api-process.mjs),
 * and the `dotnet watch` hosts of this checkout's projects (`pnpm dev` runs the API under one):
 * a host left running would see its API exit and start it again, taking the lock straight back,
 * so the hosts are stopped first. A `pnpm dev` whose API this stops ends too, as when any of its
 * processes exits: start it again after the build.
 *
 * Exits 0 when nothing is left running — including when nothing was — and 1 when a process
 * survived being stopped, since the build that follows would fail on the same lock.
 */
import { apiBinDir, apiSourceDir, dropDeadApiRecords, listProcesses, matchApiProcesses, matchWatchHosts } from "./lib/api-process.mjs";
import { stopTrees } from "./lib/local-api.mjs";
import { APPS, REPO_ROOT } from "./lib/project-config.mjs";

const LIST_ONLY = process.argv.includes("--list") || process.argv.includes("--help");

let found;
let processes;
try {
  // Every app's API: a build compiles the whole solution, so any of them can hold the lock.
  processes = listProcesses();
  // The watch hosts first, so none of them restarts the API it supervises once that is stopped.
  const hosts = APPS.flatMap((app) => matchWatchHosts(processes, apiSourceDir(REPO_ROOT, app)));
  const apis = APPS.flatMap((app) => matchApiProcesses(processes, apiBinDir(REPO_ROOT, app)));
  found = [...hosts, ...apis.filter((p) => !hosts.some((h) => h.pid === p.pid))];
} catch (err) {
  // Not being able to look is not a reason to fail a build that may well not be locked.
  console.log(`stop-api: ${err.message}; carrying on without stopping anything.`);
  process.exit(0);
}

if (!found.length) {
  console.log("stop-api: no running API from this checkout.");
  process.exit(0);
}

for (const p of found) {
  console.log(`stop-api: ${LIST_ONLY ? "would stop" : "stopping"} pid ${p.pid} — ${(p.commandLine || p.exe).slice(0, 200)}`);
}
if (LIST_ONLY) process.exit(0);

// What ignores being told to stop, as `dotnet watch` does on Linux, is forced after 5 seconds.
const survivors = await stopTrees(found.map((p) => p.pid), { processes });

dropDeadApiRecords(REPO_ROOT);

if (survivors.length) {
  console.log(`stop-api: still running: ${survivors.join(", ")}. Stop it by hand before building.`);
  process.exit(1);
}
console.log(`stop-api: stopped ${found.length} process(es).`);
