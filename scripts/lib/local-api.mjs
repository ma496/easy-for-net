/**
 * The local API of one app: found or started on the current source, waited for, and stopped.
 *
 * - `findOrStartApi` is the whole of it for a caller that only needs an API (`local-api up`, which
 *   verify runs): it adopts one that is proven to be the wanted one, or starts its own.
 * - `startApi` and `waitForApi` are its two halves, for a caller that starts other processes in
 *   between, keeps its own ports, or started the API itself.
 * - `stopApi` stops the API recorded for an app; `stopRecorded` stops any recorded process by the
 *   same rules, the stack's web app and proxy included. `stopTrees` is the stop itself, for a caller
 *   that already knows the processes are its own.
 *
 * `/health` proves the checkout an API runs from, and the record in `.agent-runs/api-<port>.json`
 * proves its app, its process and the source it was started on (lib/api-freshness.mjs).
 *
 * A record names a process by its pid, and a pid outlives its process: once that has gone, the
 * system hands the number to some other program. So a recorded process is stopped only while it is
 * alive and its command line still shows it to be the one recorded, and a stop returns only once
 * the process and everything below it have gone, so its port and its build output are free. What
 * ignores being told to stop is forced, again only while it is still the process it was.
 */
import { closeSync, mkdirSync, openSync, readFileSync, realpathSync } from "node:fs";
import { dirname, join } from "node:path";
import { setTimeout as sleep } from "node:timers/promises";
import { backendFingerprint, freshnessVerdict, otherAppReason, readApiRecord, removeApiRecord } from "./api-freshness.mjs";
import { apiAdoptionVerdict } from "./api-identity.mjs";
import { apiBinDir, isRecordedApiProcess, listProcesses, matchApiProcesses, recordedApiAlive, separateBinDir } from "./api-process.mjs";
import { ensureDependencies, notAnsweringReason, taskDependencies } from "./dependencies.mjs";
import { isPortFree } from "./dev-ports.mjs";
import { logTail } from "./dev-stack.mjs";
import { IS_WINDOWS, descendantsOf, isAlive, killOne, killTree, spawnNode } from "./proc.mjs";
import { config } from "./project-config.mjs";

/** How long an API may take to answer once started. */
export const WAIT_SECONDS = 300;

/** How long a stopped process may take to shut down; an API finishes its requests and jobs first. */
export const STOP_SECONDS = 30;

/**
 * How long a process that is told to stop is left to do so before it is forced. `dotnet watch` ignores
 * being told on Linux, and would hold its caller up for the whole wait.
 */
const POLITE_SECONDS = 5;

/** How many ports are tried when other processes keep taking them, and how far up they are looked for. */
const PORT_ATTEMPTS = 3;
const PORT_RANGE = 60;

/** @typedef {{ name: string, backend: string }} App  an `apps` entry of the config */

/**
 * Find or start the API of `app`, serving the current source.
 *
 * One already answering is adopted only when it is proven to be this checkout's, this app's, alive
 * and on the current source. A stale one of this app is stopped and replaced on its port; anything
 * else is left alone and the next free port is used. When this fails, nothing it started is left.
 *
 * @param {string} repoRoot
 * @param {object} options
 * @param {App} options.app
 * @param {number} [options.port]         where to look and, when that port is free, to start
 * @param {string} [options.url]          the one address to look at, whatever `port` is; implies `adoptOnly`
 * @param {boolean} [options.adoptOnly]   start and stop nothing
 * @param {number} [options.waitSeconds]
 * @param {(message: string) => void} [options.log]  progress
 * @returns {Promise<{ ok: true, url: string, port: number, started: boolean } | { ok: false, reason: string }>}
 */
export async function findOrStartApi(repoRoot, { app, port, url: pinned, adoptOnly = Boolean(pinned), waitSeconds = WAIT_SECONDS, log = () => {} }) {
  const url = pinned ?? urlOf(port);
  const at = pinned ? portOf(pinned) : port;
  const found = await judgeRunningApi(repoRoot, { app, port: at, url });
  if (found.verdict === "fresh") {
    log(`using the API already serving at ${url}: ${found.reason}.`);
    return { ok: true, url, port: at, started: false };
  }
  if (adoptOnly) {
    const reason = found.verdict === "silent" ? `nothing is serving at ${url}` : `the API at ${url} cannot be used: ${found.reason}`;
    return { ok: false, reason: `${reason}.` };
  }

  // Before anything is stopped: a stale API is worth more than none.
  const down = ensureDependencies(taskDependencies(config), { cwd: repoRoot, log, env: { ...process.env, EFN_APP: app.name } });
  if (down.length > 0) return { ok: false, reason: notAnsweringReason(down) };

  if (found.verdict === "stale") {
    log(`replacing the API at ${url}: ${found.reason}.`);
    const stopped = await stopApi(repoRoot, { app, port: at });
    if (!stopped.ok) log(`${stopped.message} Starting another on the next free port.`);
  } else if (found.verdict !== "silent") {
    log(`leaving the API at ${url} alone: ${found.reason}.`);
  }

  const tried = [];
  for (let candidate = port; candidate < port + PORT_RANGE && candidate <= 65535 && tried.length < PORT_ATTEMPTS; candidate++) {
    if (!(await isPortFree(candidate)) || hasLiveRecord(repoRoot, candidate)) continue;
    tried.push(candidate);
    log(`starting the API of ${app.name} on :${candidate}...`);
    const attempt = await startAndWait(repoRoot, { app, port: candidate, waitSeconds, log });
    if (attempt.ok) return { ok: true, url: urlOf(candidate), port: candidate, started: true };
    if (!attempt.portLost) return { ok: false, reason: attempt.reason };
    log(`${attempt.reason} Trying the next free port.`);
  }
  return {
    ok: false,
    reason: tried.length > 0 ? `other processes took every port tried: ${tried.join(", ")}.` : `no free port was found from ${port} up.`,
  };
}

/**
 * Start the API of `app` on `port`, detached, logging to `logPath`. It records itself. Rejects, with
 * nothing left running, when it cannot be started.
 *
 * The launcher is detached on every system, since a process still attached to its caller's console on
 * Windows ends with it. The caller's environment reaches it, `SERVICE_PREBUILT` included, with `env` on top.
 *
 * While a running API holds the app's build output, a build there fails on Windows and changes files
 * under that API elsewhere. This one is then built into the app's separate folder and run from it.
 *
 * @param {string} repoRoot
 * @param {{ app: App, port: number, env?: Record<string, string>, logPath?: string, log?: (message: string) => void }} options
 * @returns {Promise<{ pid: number, logPath: string }>}
 */
export async function startApi(repoRoot, { app, port, env = {}, logPath = join(repoRoot, ".agent-runs", `api-${port}.log`), log = () => {} }) {
  const buildTo = chooseBuildFolder(repoRoot, app);
  if (buildTo) log(`a running API holds the build output of ${app.name}, so this one is built into ${buildTo}.`);
  mkdirSync(dirname(logPath), { recursive: true });
  const out = openSync(logPath, "w");
  try {
    const child = spawnNode([join(repoRoot, "scripts", "serve-api.mjs"), "--app", app.name, ...(buildTo ? ["--build-to", buildTo] : [])], {
      cwd: repoRoot,
      detached: true,
      stdio: ["ignore", out, out],
      env: { ...process.env, ...env, EFN_APP: app.name, PORT: String(port) },
    });
    await new Promise((resolve, reject) => child.once("spawn", resolve).once("error", reject));
    child.unref();
    return { pid: child.pid, logPath };
  } finally {
    closeSync(out);
  }
}

/**
 * The separate folder to build the API of `app` into, or null when its usual build output is free.
 * Throws when both are held: a build would break one of the APIs running from them.
 */
function chooseBuildFolder(repoRoot, app) {
  let processes;
  try {
    processes = listProcesses();
  } catch {
    return null; // Nothing says it is held, and a build that fails on it says so itself.
  }
  if (matchApiProcesses(processes, apiBinDir(repoRoot, app)).length === 0) return null;
  const folder = separateBinDir(repoRoot, app);
  const holders = matchApiProcesses(processes, folder);
  if (holders.length > 0) {
    throw new Error(`running APIs hold both its build output and ${folder} (pid ${holders.map((p) => p.pid).join(", ")}); stop one of them`);
  }
  // Ends in a slash so that a launcher still building there is found as a holder, like the API it will run.
  return `${folder}/`;
}

/**
 * Wait for the API of `app` to answer on `port`, for as long as the process that was started lives.
 *
 * - `up`: the wanted API answers.
 * - `other`: something else does. Another program, another checkout's API or another app's.
 * - `exited`: the process `pid` has gone.
 * - `timeout`: none of these within `waitSeconds`.
 *
 * It starts and stops nothing. `reason` is a clause for the caller's own sentence.
 *
 * @param {string} repoRoot
 * @param {{ app: App, port: number, pid: number, waitSeconds?: number }} options
 * @returns {Promise<{ outcome: "up" | "other" | "exited" | "timeout", ok: boolean, reason: string }>}
 */
export async function waitForApi(repoRoot, { app, port, pid, waitSeconds = WAIT_SECONDS }) {
  const end = (outcome, reason) => ({ outcome, ok: outcome === "up", reason });
  const deadline = Date.now() + waitSeconds * 1000;
  for (;;) {
    const health = await readHealth(urlOf(port));
    // A server error is an API that is not ready yet: /health answers 503 until its database does.
    if (health && health.status < 500) {
      const whose = ownershipVerdict(repoRoot, { health, app, record: readApiRecord(repoRoot, port) });
      if (!whose.ok) return end("other", `something else answered on :${port}: ${whose.reason}`);
      if (isAlive(pid)) return end("up", `it answers on :${port}`);
    }
    if (!isAlive(pid)) return end("exited", "its process exited");
    if (Date.now() >= deadline) return end("timeout", `no answer within ${waitSeconds} second${waitSeconds === 1 ? "" : "s"}`);
    await sleep(500);
  }
}

/**
 * Stop the API recorded on `port`, when it is the one of `app`, by the rules of `stopRecorded`. Another
 * app's is left alone with its record, and that is a failure; nothing recorded is not.
 *
 * @param {string} repoRoot
 * @param {{ app: App, port: number, waitSeconds?: number }} options
 * @returns {Promise<{ ok: boolean, message: string }>}
 */
export async function stopApi(repoRoot, { app, port, waitSeconds = STOP_SECONDS }) {
  const record = readApiRecord(repoRoot, port);
  if (!record) return { ok: true, message: `no API is recorded on :${port}.` };
  if (record.app !== app.name && isAlive(record.pid)) {
    return { ok: false, message: `leaving the API recorded on :${port} alone: ${otherAppReason(record, app.name)}.` };
  }
  const [{ ok, message }] = await stopRecorded([recordedApi(repoRoot, { port, pid: record.pid })], { waitSeconds });
  return { ok, message };
}

/** Start an API and wait for it; when it does not come up, stop it and say whether only its port was lost. */
async function startAndWait(repoRoot, { app, port, waitSeconds, log }) {
  let started;
  try {
    started = await startApi(repoRoot, { app, port, log });
  } catch (err) {
    return { ok: false, portLost: false, reason: `the API of ${app.name} could not be started: ${err.message}.` };
  }
  const { pid, logPath } = started;
  const waited = await waitForApi(repoRoot, { app, port, pid, waitSeconds });
  if (waited.ok) return { ok: true };
  const left = await stopStarted(repoRoot, { port, pid });
  // A process that could not bind its port dies of it, and then something else holds the port.
  const portLost = waited.outcome === "other" || (waited.outcome === "exited" && !(await isPortFree(port)));
  if (!portLost) log(`the last lines of ${logPath}:\n${readTail(logPath)}`);
  const why = portLost && waited.outcome === "exited" ? `something else took :${port}` : waited.reason;
  // What could not be stopped must be named, and starting more beside it would only add to it.
  return {
    ok: false,
    portLost: portLost && !left,
    reason: `the API of ${app.name} did not come up on :${port}: ${why}.${left ? ` ${left}` : ""}`,
  };
}

/**
 * Stop an API this process has just started, which needs no proof of whose it is. Its launcher may
 * already be dead with the API it ran still there. Returns what is left to tell the user, or "".
 */
async function stopStarted(repoRoot, { port, pid }) {
  const [result] = await stopRecorded([recordedApi(repoRoot, { port, pid })]);
  if (result.outcome !== "gone") return result.ok ? "" : result.message;
  const orphans = () => {
    const processes = listProcesses();
    const tree = treeOf(pid, processes);
    return processes.map((p) => p.pid).filter((p) => p !== pid && tree.includes(p));
  };
  try {
    const found = orphans();
    for (const orphan of found) killTree(orphan);
    const left = await waitForExit(found, STOP_SECONDS);
    return left.length > 0 ? `What it started is still running: pid ${left.join(", ")}.` : "";
  } catch (err) {
    return `What it started may still be running: ${err.message}.`;
  }
}

/**
 * What answers at `url`, judged as the API of `app`: `fresh`, `stale`, `unknown` (it is not the wanted
 * one, or nothing proves that it is) or `silent` (nothing answers).
 */
async function judgeRunningApi(repoRoot, { app, port, url }) {
  const health = await readHealth(url);
  if (!health) return { verdict: "silent", reason: "nothing answers" };
  const whose = ownershipVerdict(repoRoot, { health });
  if (!whose.ok) return { verdict: "unknown", reason: whose.reason };
  return freshnessVerdict(readApiRecord(repoRoot, port), backendFingerprint(repoRoot, app), recordedApiAlive(repoRoot), app.name);
}

/** Whether what answered is an API of this checkout and, when `app` is given, its record names that app. */
function ownershipVerdict(repoRoot, { health, app, record }) {
  if (health.status !== 200) return { ok: false, reason: `its /health answered HTTP ${health.status}` };
  const { adopt, reason } = apiAdoptionVerdict(health.body, realpathSync(repoRoot));
  if (!adopt || !app) return { ok: adopt, reason };
  if (record?.app === app.name) return { ok: true, reason };
  return { ok: false, reason: record ? otherAppReason(record, app.name) : "no record says which app it is" };
}

/** What `/health` answered, its `body` null when it is not JSON, or null when nothing answered. */
async function readHealth(url) {
  try {
    const res = await fetch(`${url}/health`, { signal: AbortSignal.timeout(2000) });
    return { status: res.status, body: await res.json().catch(() => null) };
  } catch {
    return null;
  }
}

/** Whether a live API is recorded on a port it does not hold yet, as one still building is. */
function hasLiveRecord(repoRoot, port) {
  const record = readApiRecord(repoRoot, port);
  return Boolean(record) && recordedApiAlive(repoRoot)(record.pid);
}

const urlOf = (port) => `http://localhost:${port}`;

/** The port a URL names, its scheme's default included. */
function portOf(url) {
  const { port, protocol } = new URL(url);
  return Number(port) || (protocol === "https:" ? 443 : 80);
}

function readTail(path) {
  try {
    return logTail(readFileSync(path, "utf8"));
  } catch {
    return "(it could not be read)";
  }
}

/**
 * @typedef {{ pid: number, ppid: number, pgid?: number, exe: string, commandLine: string }} Listed
 * @typedef {object} Recorded
 * @property {string} name     what messages call it
 * @property {number} [pid]    the recorded pid
 * @property {(p: Listed, processes: Listed[]) => boolean} isOurs  whether that pid is still the process recorded
 * @property {() => void} [dropRecord]  called when the record no longer names a process to stop
 */

/**
 * The local API recorded on `port`, for `stopRecorded`. `pid` is the one the caller recorded
 * itself; left out, it is the one in the API's own record.
 *
 * @returns {Recorded}
 */
export function recordedApi(repoRoot, { port, pid = readApiRecord(repoRoot, port)?.pid }) {
  return {
    name: "api",
    pid,
    isOurs: (p) => isRecordedApiProcess(p, repoRoot),
    // An API killed outright never removes its own record. One that names another pid is not this API's.
    dropRecord: () => removeApiRecord(repoRoot, port, pid),
  };
}

/** Which of these recorded processes are running and still the ones recorded: what `stopRecorded` would stop. */
export function stillOurs(recorded) {
  try {
    const processes = listProcesses();
    return recorded.filter((r) => {
      const p = processes.find((q) => q.pid === r.pid);
      return Boolean(p) && r.isOurs(p, processes);
    });
  } catch {
    return []; // Nothing is proven.
  }
}

/**
 * Stop recorded processes, each with everything below it, and wait until they have gone. What is still
 * there after POLITE_SECONDS is forced, as long as it is provably the process listed before the stop.
 *
 * - `stopped`: it was ours and it has gone.
 * - `gone`: it had already gone.
 * - `reused`: the pid now belongs to something else, which is left alone.
 * - `survived`: it was ours and is still running after `waitSeconds`, however it was stopped.
 * - `unlisted`: processes could not be listed, so nothing was proven and nothing was stopped.
 *
 * The record is dropped for the first three. The last two are failures (`ok` is false) and keep it.
 * `message` is a sentence for the user.
 *
 * @param {Recorded[]} recorded
 * @param {{ waitSeconds?: number }} [options]
 * @returns {Promise<(Recorded & { outcome: "stopped" | "gone" | "reused" | "survived" | "unlisted", ok: boolean, message: string })[]>}
 */
export async function stopRecorded(recorded, { waitSeconds = STOP_SECONDS } = {}) {
  const alive = recorded.filter((r) => isPid(r.pid) && isAlive(r.pid));
  const outcomes = new Map();
  // One listing, taken before anything is stopped: when it fails, nothing has been.
  let processes = [];
  try {
    if (alive.length > 0) processes = listProcesses();
  } catch (err) {
    for (const r of alive) {
      outcomes.set(r, ["unlisted", `${r.name} (pid ${r.pid}) was not stopped: ${err.message}, so nothing proves what it is.`]);
    }
  }

  // One that is already ending shows no command line to know it by, and nothing is left to tell it: only to wait.
  const ending = alive.filter((r) => processes.some((p) => p.pid === r.pid && p.exiting));
  const stuck = await waitForExit(ending.map((r) => r.pid), waitSeconds);
  for (const r of ending.filter((r) => stuck.includes(r.pid))) {
    outcomes.set(r, ["survived", `${r.name} (pid ${r.pid}) is ending and is still there after ${waitSeconds} seconds.`]);
  }

  const trees = new Map();
  for (const r of alive.filter((r) => !outcomes.has(r) && !ending.includes(r))) {
    const p = processes.find((q) => q.pid === r.pid);
    // Not listed: it went since it was found alive, or only its exit status is left.
    if (!p) continue;
    if (r.isOurs(p, processes)) trees.set(r, treeOf(r.pid, processes));
    else outcomes.set(r, ["reused", `${r.name} (pid ${r.pid}) now belongs to something else; leaving it alone.`]);
  }

  const left = await stopTrees([...trees.keys()].map((r) => r.pid), { processes, waitSeconds });
  for (const [r, tree] of trees) {
    const survivors = tree.filter((pid) => left.includes(pid));
    if (survivors.length === 0) {
      outcomes.set(r, ["stopped", `stopped ${r.name} (pid ${r.pid}).`]);
      continue;
    }
    const below = survivors.filter((pid) => pid !== r.pid);
    outcomes.set(r, [
      "survived",
      `${r.name} (pid ${r.pid}) was told to stop and is still running after ${waitSeconds} seconds` +
        `${below.length > 0 ? ` (still there below it: pid ${below.join(", ")})` : ""}.`,
    ]);
  }

  return recorded.map((r) => {
    const [outcome, message] = outcomes.get(r) ?? ["gone", `${r.name}${isPid(r.pid) ? ` (pid ${r.pid})` : ""} was no longer running.`];
    const ok = outcome !== "survived" && outcome !== "unlisted";
    if (ok) r.dropRecord?.();
    return { ...r, outcome, ok, message };
  });
}

/**
 * Stop these processes, each with everything below it, and wait until they have gone: told to stop, then
 * forced after POLITE_SECONDS. The caller has proven that they are its own, by starting them or by finding
 * them in `processes`. Without a listing only the processes named are told and waited for, and none is forced.
 *
 * @param {number[]} pids
 * @param {{ processes?: ReturnType<typeof listProcesses>, waitSeconds?: number }} [options] `processes`: the
 *   listing that proved them; taken now when left out
 * @returns {Promise<number[]>} the pids still running after `waitSeconds`
 */
export async function stopTrees(pids, { processes = processesOrNone(), waitSeconds = STOP_SECONDS } = {}) {
  const all = new Set();
  const told = new Set();
  for (const root of pids) {
    for (const pid of treeOf(root, processes)) if (pid !== process.pid) all.add(pid);
  }
  for (const root of pids) {
    if (told.has(root)) continue;
    killTree(root);
    for (const p of processes) if (p.pid === root || p.pgid === root) told.add(p.pid);
  }
  // `killTree` reaches the group a process leads. One that leads none is told alone, and `dotnet watch` does
  // not pass it on, so its API would only ever be forced. Windows has told the whole tree already.
  if (!IS_WINDOWS) for (const pid of all) if (!told.has(pid)) tell(pid);

  const politeSeconds = Math.min(POLITE_SECONDS, waitSeconds / 2);
  const left = await waitForExit([...all], politeSeconds);
  if (left.length === 0) return left;
  force(left, processes);
  return waitForExit(left, waitSeconds - politeSeconds);
}

/** Every process, or none when they cannot be listed. */
export function processesOrNone() {
  try {
    return listProcesses();
  } catch {
    return [];
  }
}

function tell(pid) {
  try {
    process.kill(pid, "SIGTERM");
  } catch {
    // Gone already.
  }
}

const isPid = (pid) => Number.isInteger(pid) && pid > 0;

/**
 * End these processes without asking, each only while it is the one in `before`, the listing that proved it
 * ours: the same command line in the same process group. A pid that has passed to another program since is
 * left alone. Windows has none to force, since being told to stop ends a process there.
 */
function force(pids, before) {
  if (IS_WINDOWS) return;
  let now;
  try {
    now = listProcesses();
  } catch {
    return; // Nothing proves what they are now; what is left is reported.
  }
  const find = (processes, pid) => processes.find((p) => p.pid === pid);
  for (const pid of pids) {
    const was = find(before, pid);
    const is = find(now, pid);
    if (was && is && is.pgid === was.pgid && is.commandLine === was.commandLine) killOne(pid);
  }
}

/** `pid`, everything below it, and the process group it leads: a child can outlive the parent that linked it. */
function treeOf(pid, processes) {
  const below = descendantsOf(processes.map((p) => [p.pid, p.ppid]), pid);
  const group = processes.filter((p) => p.pgid === pid).map((p) => p.pid);
  return [...new Set([pid, ...below, ...group])];
}

/** Wait until every pid has gone; the ones still running after `seconds`. */
export async function waitForExit(pids, seconds) {
  const deadline = Date.now() + seconds * 1000;
  // Never a blocking wait: a process this one started counts as alive until its exit has been read.
  for (let left = stillRunning(pids); ; left = stillRunning(left)) {
    if (left.length === 0 || Date.now() >= deadline) return left;
    await sleep(250);
  }
}

/**
 * The pids still running. Where nothing collects the exit of an orphan (a container with no init
 * process) its pid stays alive for good, and the listing is what tells.
 */
function stillRunning(pids) {
  const alive = pids.filter(isAlive);
  if (alive.length === 0 || IS_WINDOWS) return alive;
  try {
    const listed = new Set(listProcesses().map((p) => p.pid));
    return alive.filter((pid) => listed.has(pid));
  } catch {
    return alive;
  }
}
