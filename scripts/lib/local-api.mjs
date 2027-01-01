/**
 * This checkout's local API: for now, how it is stopped.
 *
 * A record names a process by its pid, and a pid outlives its process: once that has gone, the
 * system hands the number to some other program. So a recorded process is stopped only while it is
 * alive and its command line still shows it to be the one recorded, and a stop returns only once
 * the process and everything below it have gone, so its port and its build output are free.
 *
 * `stopRecorded` follows that rule for any recorded process, so the stack's web app and proxy are
 * stopped by it too; `recordedApi` is the local API as it takes one.
 */
import { setTimeout as sleep } from "node:timers/promises";
import { readApiRecord, removeApiRecord } from "./api-freshness.mjs";
import { isRecordedApiProcess, listProcesses } from "./api-process.mjs";
import { IS_WINDOWS, descendantsOf, isAlive, killTree } from "./proc.mjs";

/** How long a stopped process may take to shut down; an API finishes its requests and jobs first. */
export const STOP_SECONDS = 30;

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

/**
 * Stop recorded processes, each with everything below it, and wait until they have gone.
 *
 * - `stopped`: it was ours and it has gone.
 * - `gone`: it had already gone.
 * - `reused`: the pid now belongs to something else, which is left alone.
 * - `survived`: it was ours and is still running after `waitSeconds`.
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

  const trees = new Map();
  for (const r of alive.filter((r) => !outcomes.has(r))) {
    const p = processes.find((q) => q.pid === r.pid);
    // Not listed: it went since it was found alive, or only its exit status is left.
    if (!p) continue;
    if (r.isOurs(p, processes)) trees.set(r, treeOf(r.pid, processes));
    else outcomes.set(r, ["reused", `${r.name} (pid ${r.pid}) now belongs to something else; leaving it alone.`]);
  }

  for (const r of trees.keys()) killTree(r.pid);
  const left = await waitForExit([...trees.values()].flat(), waitSeconds);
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

const isPid = (pid) => Number.isInteger(pid) && pid > 0;

/** `pid`, everything below it, and the process group it leads: a child can outlive the parent that linked it. */
function treeOf(pid, processes) {
  const below = descendantsOf(processes.map((p) => [p.pid, p.ppid]), pid);
  const group = processes.filter((p) => p.pgid === pid).map((p) => p.pid);
  return [...new Set([pid, ...below, ...group])];
}

/** Wait until every pid has gone; the ones still running after `seconds`. */
async function waitForExit(pids, seconds) {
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
