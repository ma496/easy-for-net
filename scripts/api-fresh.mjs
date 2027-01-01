#!/usr/bin/env node
/**
 * Is the API recorded on a port serving the backend source as it is now?
 *
 *   node scripts/api-fresh.mjs --port 5000           # exit 0 fresh, 1 stale, 5 unknown — with the reason
 *   node scripts/api-fresh.mjs --port 5000 --stop    # stop the API recorded there and drop its record
 *   node scripts/api-fresh.mjs --port 5000 --app web # the same questions of one app's API only
 *
 * Every script that starts an API records it in `.agent-runs/api-<port>.json` (serve-api.mjs,
 * and stack.mjs for the API it runs from its own build folder); lib/api-freshness.mjs holds the
 * record and the fingerprint. Whatever would adopt an API that is already running — verify's live
 * check (`verify.service.freshness` in agentic.config.json), the browser-check stack — asks this
 * first: a stale one is stopped and replaced, and one nothing recorded is never adopted.
 *
 * With `--app <name>` the API must be that app's: another app's is unknown, and `--stop` leaves it
 * running and exits 1. Without it the app is the record's own.
 */
import { backendFingerprint, freshnessVerdict, readApiRecord, removeApiRecord } from "./lib/api-freshness.mjs";
import { recordedApiAlive } from "./lib/api-process.mjs";
import { isAlive, killTree, scriptArgs, sleepSync } from "./lib/proc.mjs";
import { APPS, REPO_ROOT, appArg, selectApp } from "./lib/project-config.mjs";

const args = scriptArgs();
const portAt = args.indexOf("--port");
const port = Number(portAt >= 0 ? args[portAt + 1] : NaN);
if (!Number.isInteger(port) || port <= 0) {
  console.error("usage: node scripts/api-fresh.mjs --port <port> [--stop] [--app <name>]");
  process.exit(2);
}

const record = readApiRecord(REPO_ROOT, port);
// An unknown name throws here rather than being compared with the record and quietly never matching.
const wanted = appArg(args) ? selectApp(appArg(args)) : null;
// Alive, and still the process that wrote the record: a launcher killed outright leaves its record
// behind, and its pid may since belong to an unrelated program, which is neither judged nor stopped.
const isRecordedApi = recordedApiAlive(REPO_ROOT);

if (args.includes("--stop")) {
  if (record && Number.isInteger(record.pid) && isRecordedApi(record.pid)) {
    if (wanted && record.app !== wanted.name) {
      console.log(`api-fresh: the API on :${port} is of ${record.app}, not of ${wanted.name}; leaving it alone.`);
      process.exit(1);
    }
    killTree(record.pid);
    for (let i = 0; i < 20 && isAlive(record.pid); i++) sleepSync(250);
    if (isAlive(record.pid)) {
      console.log(`api-fresh: the API recorded on :${port} (pid ${record.pid}) survived being stopped.`);
      process.exit(1);
    }
    console.log(`api-fresh: stopped the API recorded on :${port} (pid ${record.pid}).`);
  } else if (record && Number.isInteger(record.pid) && isAlive(record.pid)) {
    console.log(`api-fresh: pid ${record.pid}, recorded on :${port}, is no longer an API of this checkout; leaving it alone.`);
  } else {
    console.log(`api-fresh: no running API is recorded on :${port}.`);
  }
  removeApiRecord(REPO_ROOT, port);
  process.exit(0);
}

const app = wanted ?? APPS.find((a) => a.name === record?.app) ?? selectApp();
const { verdict, reason } = freshnessVerdict(record, backendFingerprint(REPO_ROOT, app), isRecordedApi, wanted?.name);
console.log(`api-fresh: the API on :${port} is ${verdict} — ${reason}.`);
// stale (1) is worth stopping and replacing on the same port; unknown (5) names nothing to stop.
process.exit({ fresh: 0, stale: 1 }[verdict] ?? 5);
