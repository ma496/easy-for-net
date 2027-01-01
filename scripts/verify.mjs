#!/usr/bin/env node
/**
 * Scope-aware verification — the gate every change is judged by before it is committed.
 *
 *   pnpm verify                     # decide from the diff what needs checking, run it
 *   pnpm verify --autostart         # bring the service up if a live check needs it
 *   pnpm verify --json              # machine-readable summary
 *   pnpm verify --scope working         # judge only uncommitted changes
 *   pnpm verify --full              # every gate step, not only those the diff reaches
 *
 * A static gate proves the code compiles, the unit suite passes, and everything builds.
 * For most products that is a weak signal on its own: a green gate says nothing about
 * whether the thing still works for a person. This looks at *what changed* and adds the
 * checks that change demands, so a session cannot report success on behaviour it
 * never exercised.
 *
 * The contract is the exit code. Non-zero means do not ship. A required check that could
 * not run counts as a failure, not as a pass with a footnote — that is the whole point.
 *
 * What "the checks that change demands" means is `verify.checks` in `agentic.config.json`:
 * each entry names a command and the paths that make it necessary. A project with no live
 * checks configures none, and this becomes a wrapper around its gate.
 *
 * A check that needs the service runs once for every app (`apps`) the change touches, one app
 * after the other, each against that app's own service. A failure in one does not stop the next.
 */
import { spawnSync } from "node:child_process";
import { mkdirSync, openSync, realpathSync, rmSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

import { apiAdoptionVerdict } from "./lib/api-identity.mjs";
import { devApiPort, isPortFree } from "./lib/dev-ports.mjs";
import { appsTouched, workingTreePaths } from "./lib/changed-paths.mjs";
import { gateBuilt, readGateReport, stepTimings } from "./lib/gate-report.mjs";
import { IS_WINDOWS, isAlive, killTree, runCommandSync, sleepSync, spawnCommand, scriptArgs } from "./lib/proc.mjs";
import { APPS, BASE_BRANCH, compileRules, config, fill } from "./lib/project-config.mjs";

// The checks are driven from this file's own directory and run against cwd.
const SCRIPTS = dirname(fileURLToPath(import.meta.url));
const ROOT = join(SCRIPTS, "..");

const argv = scriptArgs();

const flag = (name) => argv.includes(`--${name}`);
const argOf = (name, fallback) => {
  const i = argv.indexOf(`--${name}`);
  return i >= 0 && argv[i + 1] ? argv[i + 1] : fallback;
};

const SERVICE = config.verify.service;
const CHECKS = (config.verify.checks ?? []).map((c) => ({
  ...c,
  when: compileRules(c.when, `verify check "${c.name}"`),
}));

// An explicit --api names one specific server. Relocating away from it, or starting another, would
// silently ignore the operator, so an app that server does not serve is a failure rather than a move.
const PINNED_API = argv.includes("--api") ? argOf("api", "").replace(/\/$/, "") : null;

/** The port a URL names, its scheme's default included, or null when it is not a URL. */
function portOf(url) {
  if (!URL.canParse(url)) return null;
  const { port, protocol } = new URL(url);
  return Number(port) || (protocol === "https:" ? 443 : 80);
}

// Each concurrent run needs its own instance, or a live check validates whichever copy of
// the code happens to be serving rather than the one under test. The port is a
// *preference*, not a guarantee: if whatever answers there turns out to be serving some
// other checkout or another app, this run moves to a free port and starts its own.
// DEV_API_PORT, from the environment or the root .env, is where `pnpm dev` puts this checkout's API,
// so that is where an API worth adopting would be.
const PREFERRED_PORT =
  (PINNED_API && portOf(PINNED_API)) || Number(argOf("port", devApiPort({ root: ROOT, fallback: SERVICE?.port ?? 3000 })));
const PREFERRED_API = PINNED_API ?? `http://localhost:${PREFERRED_PORT}`;

// The checkout being verified. Realpath-resolved because a service reports a resolved path
// and a checkout can be reached through a symlinked parent.
let CWD = process.cwd();
try {
  CWD = realpathSync(CWD);
} catch {
  /* keep the unresolved path; the adoption check reports the mismatch either way */
}
// The branch a pull request would target. It defaulted to the work branch, which with
// `project.branch` unset is the branch checked out — so on a feature branch the merge base
// was HEAD itself, "branch" scope judged only the uncommitted tree, and committed work
// reached its pull request unverified. --base names another target.
const BASE = argOf("base", BASE_BRANCH);
// "branch" asks what a pull request would contain — every commit on this branch plus the
// working tree. That is the blast radius the owner actually reviews, so it is the default.
// "working" narrows to uncommitted changes, for quick iteration on a long-lived branch.
const SCOPE = argOf("scope", "branch");
const JSON_OUT = flag("json");
const RUNS_DIR = join(CWD, ".agent-runs");
const AUTOSTART = flag("autostart");
const KEEP_STACK = flag("keep-stack");
const FULL = flag("full");

const say = (msg) => { if (!JSON_OUT) console.log(msg); };
const run = (cmd, args, opts = {}) =>
  spawnSync(cmd, args, { encoding: "utf8", stdio: JSON_OUT ? "pipe" : "inherit", ...opts });
const capture = (cmd, args) => spawnSync(cmd, args, { encoding: "utf8" }).stdout ?? "";
const runCommand = (command, opts = {}) => {
  if (!String(command ?? "").trim()) return { status: 0, skipped: true };
  return runCommandSync(command, { encoding: "utf8", stdio: JSON_OUT ? "pipe" : "inherit", ...opts });
};

// --- 1. what changed ---------------------------------------------------------------
// Committed work on this branch plus anything still in the working tree.
function changedPaths() {
  const paths = new Set();

  const mergeBase = SCOPE === "branch" ? capture("git", ["merge-base", "HEAD", BASE]).trim() : "";
  if (mergeBase) {
    for (const p of capture("git", ["diff", "--name-only", "--no-renames", mergeBase]).split("\n")) {
      if (p.trim()) paths.add(p.trim());
    }
  }
  // Untracked files one by one: a new directory is otherwise a single line no rule matches.
  // A file moved from one app to another changed both, so a rename counts at both its paths.
  for (const p of workingTreePaths(undefined, { includeRenamedFrom: true })) paths.add(p);
  return [...paths];
}

const changed = changedPaths();
/** Every configured check, with the files that demanded it. */
const demanded = CHECKS.map((check) => ({
  check,
  touched: changed.filter((p) => check.when.some((re) => re.test(p))),
})).filter((d) => d.touched.length > 0);

say(`Changed paths: ${changed.length}`);
for (const { check, touched } of demanded) {
  say(`  ${check.name}: ${touched.length} file(s) changed — this check is required`);
}
if (!changed.length) say("  (nothing changed — running the static gate only)");

// --- 2. the static gate, always -----------------------------------------------------
const results = [];
const record = (name, status, detail) => {
  results.push({ name, status, detail });
  say(`\n[${status.toUpperCase()}] ${name}${detail ? ` — ${detail}` : ""}`);
};

// The gate is handed the paths this run judges, so a gate that scopes its steps to the diff
// (`gate.mjs --changed`) sees the committed half of a branch as well as the working tree.
// `--full` tells it to ignore them and run everything.
mkdirSync(RUNS_DIR, { recursive: true });
const changedFile = join(RUNS_DIR, `verify-changed-${process.pid}.txt`);
const gateReportFile = join(RUNS_DIR, `verify-gate-${process.pid}.json`);
writeFileSync(changedFile, changed.map((p) => `${p}\n`).join(""));
say(`\n=== gate: ${config.verify.gate}${FULL ? " (--full)" : ""} ===`);
const gate = runCommand(config.verify.gate, {
  env: {
    ...process.env,
    GATE_CHANGED_PATHS_FILE: changedFile,
    GATE_REPORT_FILE: gateReportFile,
    ...(FULL ? { GATE_FULL: "1" } : {}),
  },
});
rmSync(changedFile, { force: true });
const gateReport = readGateReport(gateReportFile);
rmSync(gateReportFile, { force: true });
const gateSteps = stepTimings(gateReport);
// The gate just compiled what the service runs, so starting it need not compile it again.
// Only a step that ran and passed in this very gate counts; anything else builds as before.
const SERVICE_PREBUILT = gateBuilt(gateReport, SERVICE?.prebuiltBy);
if (gate.status !== 0) {
  record("gate", "fail", "the static gate failed");
  if (JSON_OUT) console.log(JSON.stringify({ ok: false, results, changed, gateSteps }, null, 2));
  process.exit(1);
}
record("gate", "pass");

// --- 3. live checks, if the change demands them --------------------------------------
const liveDemanded = demanded.filter((d) => d.check.needsService);
const liveApps = appsTouched(liveDemanded.flatMap((d) => d.touched), APPS);

/** A configured command acts on the app under test: `{{app}}` names it, and EFN_APP does for the rest. */
const appEnv = (app) => ({ ...process.env, EFN_APP: app.name });

/** The parsed health body, or null when nothing readable answered. */
async function serviceHealth(url) {
  try {
    const res = await fetch(`${url}${SERVICE?.healthPath ?? "/health"}`, {
      signal: AbortSignal.timeout(2000),
    });
    if (!res.ok) return null;
    return await res.json();
  } catch {
    return null;
  }
}

const verdictFor = (health) => apiAdoptionVerdict(health, CWD, SERVICE?.identityField ?? "repoRoot");

/**
 * Whether the service on the preferred port is `app`, running the current code, by
 * `verify.service.freshness.check`: exit 0 fresh, 1 stale (a recorded service of this app the source
 * has moved past — worth stopping and replacing), anything else unknown (nothing proves what it
 * serves, or it is another app). With no check configured a service that reports this checkout is
 * taken at its word, as before.
 *
 * @returns {{ verdict: "fresh" | "stale" | "unknown", reason: string }}
 */
function serviceFreshness(app) {
  const check = SERVICE?.freshness?.check;
  if (!String(check ?? "").trim()) return { verdict: "fresh", reason: "no freshness check is configured" };
  const res = runCommandSync(fill(check, { port: PREFERRED_PORT, api: PREFERRED_API, app: app.name }), {
    encoding: "utf8",
    stdio: "pipe",
    cwd: ROOT,
    env: appEnv(app),
  });
  const said = `${res.stdout ?? ""}`.trim().split(/\r?\n/).pop()?.replace(/^[^:]*:\s*/, "").replace(/\.$/, "");
  if (res.status === 0) return { verdict: "fresh", reason: said || "it is running the current code" };
  return {
    verdict: res.status === 1 ? "stale" : "unknown",
    reason: said || (res.status === 1 ? "it is running code older than the tree" : "nothing proves which code it runs"),
  };
}

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
/** Wait until `done()` holds; whether it did before `seconds` passed. */
async function waitUntil(done, seconds) {
  const deadline = Date.now() + seconds * 1000;
  while (!(await done())) {
    if (Date.now() >= deadline) return false;
    await sleep(250);
  }
  return true;
}
/** Why the service of the app being checked could not be used, for its result. */
let liveFailure = "";
/** How long a stopped service may take to shut down. */
const STOP_SECONDS = 30;
/** The service running for the app being checked, if this run started it: `{ app, port, pid, url }`. */
let ownService = null;
const recordPath = (port) => join(RUNS_DIR, `dev-service-${port}.json`);

/**
 * True when nothing already holds the port.
 *
 * Bound on every interface on purpose: a container publishes `*:PORT`, and a probe bound
 * only to 127.0.0.1 slips in beside it and reports the port free. This is still only a
 * hint — the identity re-check after startup is what actually stops a wrong adoption.
 */
/**
 * Free for a loopback listener: nothing answers there and both loopback addresses bind. A bind
 * alone is not enough on Windows or macOS, where it succeeds beside another app's wildcard listener.
 */
function portFree(port) {
  return isPortFree(port);
}

/** Ports to try, preferred one first, then upwards past whatever is squatting. */
async function freePorts(preferred, limit) {
  const found = [];
  for (let port = preferred; port < preferred + 60 && found.length < limit; port++) {
    if (await portFree(port)) found.push(port);
  }
  return found;
}

/**
 * Start this checkout's own service for `app` on `port` and wait for it to answer *as this checkout*.
 *
 * The identity re-check on the way up is not paranoia: two parallel runs can pick the same
 * free port, and the loser must not quietly measure the winner's code.
 *
 * @returns {Promise<"up" | "taken" | "timeout">} — "taken" is worth another port, a
 *   "timeout" is the service failing to boot and would time out again on the next one.
 */
async function startOwnService(app, port) {
  mkdirSync(RUNS_DIR, { recursive: true });
  const log = openSync(join(RUNS_DIR, `dev-service-${port}.log`), "a");
  // Its own process group on POSIX, so the whole process tree can be stopped again at the
  // end. Windows needs no group for that — killTree walks the tree — and a detached child
  // there would open a console window of its own.
  const child = spawnCommand(fill(SERVICE.start, { port, app: app.name }), {
    cwd: CWD,
    env: {
      ...appEnv(app),
      [SERVICE.portEnv ?? "PORT"]: String(port),
      ...(SERVICE_PREBUILT ? { SERVICE_PREBUILT: "1" } : {}),
    },
    detached: !IS_WINDOWS,
    windowsHide: true,
    stdio: ["ignore", log, log],
  });
  child.unref();

  const url = `http://localhost:${port}`;
  // Written before it is known to be healthy: a run that dies mid-startup still leaves a
  // record, so the next run can tell its own leftovers from a stranger on the port.
  writeFileSync(
    recordPath(port),
    `${JSON.stringify({ app: app.name, port, pid: child.pid, repoRoot: CWD, startedAt: new Date().toISOString() }, null, 2)}\n`,
  );
  ownService = { app, port, pid: child.pid, url };

  const waitSeconds = Number(SERVICE.startTimeoutSeconds ?? 120);
  const deadline = Date.now() + waitSeconds * 1000;
  while (Date.now() < deadline) {
    await sleep(500);
    const health = await serviceHealth(url);
    if (!health) continue;
    const verdict = verdictFor(health);
    if (verdict.adopt) {
      say(`The service this run started is serving on :${port}.`);
      return "up";
    }
    say(`Something else took :${port} — ${verdict.reason}.`);
    return "taken";
  }
  say(
    `The service did not come up on :${port} within ${waitSeconds}s — see ` +
      `${join(RUNS_DIR, `dev-service-${port}.log`)}.`,
  );
  return "timeout";
}

/** Stop the service this run started, wait for it to go, and drop its record. */
async function stopOwnService() {
  if (!ownService) return;
  const { app, port, pid, url } = ownService;
  // The whole tree, so a child dies with its parent rather than outliving it.
  killTree(pid);
  // The start made it lead a process group on POSIX, which is there while any of the tree is.
  const gone = await waitUntil(() => !isAlive(IS_WINDOWS ? pid : -pid), STOP_SECONDS);
  if (gone) rmSync(recordPath(port), { force: true });
  // A service killed outright never removes the record it keeps of itself; the configured stop
  // drops it (the process is gone, so it stops nothing), or it would outlive its pid.
  if (String(SERVICE?.freshness?.stop ?? "").trim()) {
    runCommandSync(fill(SERVICE.freshness.stop, { port, api: url, app: app.name }), { stdio: "ignore", cwd: ROOT, env: appEnv(app) });
  }
  say(
    gone
      ? `Stopped the service this run started on :${port}.`
      : `The service this run started on :${port} (pid ${pid}) was told to stop and is still shutting down.`,
  );
  ownService = null;
}

/**
 * Bring up whatever the service depends on — a database, a queue, a cache.
 *
 * Shared by every run on this machine, and deliberately so: a dependency started per run
 * would give each one a different database and make the live checks disagree for reasons
 * that have nothing to do with the change. So: if it is already healthy, do nothing. The probe
 * follows `app`, since each app's settings name its own.
 */
function ensureDependencies(app) {
  const env = appEnv(app);
  for (const dep of SERVICE?.dependsOn ?? []) {
    const healthy = () =>
      dep.healthyWhen ? (runCommand(dep.healthyWhen, { stdio: "pipe", env }).stdout ?? "").trim() !== "" : false;
    if (healthy()) {
      say(`${dep.name} is already up — starting the service only.`);
      continue;
    }
    // With no start command there is nothing to run, and announcing a start and then waiting
    // out the health timeout only hides that. Say which dependency, and stop.
    if (!String(dep.start ?? "").trim()) {
      liveFailure =
        `${dep.name} is down, and agentic.config.json gives no command to start it, so the ` +
        "required check(s) could not run. Start it and verify again.";
      return false;
    }
    say(`${dep.name} is down — starting it.`);
    const started = runCommand(dep.start, { cwd: ROOT, env });
    if (started.status !== 0) {
      liveFailure = `${dep.name} could not be started, so the required check(s) could not run.`;
      return false;
    }
    for (let i = 0; i < Number(dep.waitSeconds ?? 60) / 2 && !healthy(); i++) {
      sleepSync(2000);
    }
    if (!healthy()) {
      liveFailure = `${dep.name} did not become healthy, so the required check(s) could not run.`;
      return false;
    }
  }
  return true;
}

/**
 * Find or start a service that is provably running `app` from *this* checkout.
 *
 * Returning the moment anything answers on the port is how a checkout's live check comes to
 * report PASS while exercising some other code: a container publishes the same port, a stale dev
 * server from an earlier run does the same thing, and so does this checkout's other app. So an
 * already-running service is adopted only when it reports this directory and its record names this
 * app; otherwise this run starts its own on a free port, and if it cannot, the live check fails.
 * Sets `liveFailure` with the reason.
 *
 * @returns {Promise<{ api: string, port: number } | null>} where the app's service is, or null
 */
async function ensureService(app) {
  if (!SERVICE) {
    liveFailure =
      "a check needs the app running, but `verify.service` is not configured in " +
      "agentic.config.json, so nothing knows how to start it.";
    return null;
  }

  const existing = await serviceHealth(PREFERRED_API);
  let verdict = existing ? verdictFor(existing) : null;
  // Set when the service on the port was refused as stale and stopped: this run then starts
  // its own on that same port rather than stepping past it.
  let freedStale = false;

  if (verdict?.adopt) {
    // Serving this checkout is not the same as serving this app, or its current code: nothing
    // stops an API after a backend edit, so ask whose it is and whether the source moved on.
    const fresh = serviceFreshness(app);
    if (fresh.verdict === "fresh") {
      say(`\nUsing the service already serving at ${PREFERRED_API} — ${verdict.reason}, and ${fresh.reason}.`);
      return { api: PREFERRED_API, port: PREFERRED_PORT };
    }
    verdict = { adopt: false, reason: fresh.reason, olderCode: fresh.verdict === "stale" };
    if (fresh.verdict === "stale" && !PINNED_API && AUTOSTART) {
      say(`\nRefusing the service at ${PREFERRED_API}: ${fresh.reason} — stopping it to start this run's own there.`);
      const stopped = runCommand(fill(SERVICE.freshness.stop, { port: PREFERRED_PORT, api: PREFERRED_API, app: app.name }), { env: appEnv(app) });
      // What it recorded may go before the server it ran does, which holds the port until it has shut down.
      freedStale = stopped.status === 0 && (await waitUntil(() => portFree(PREFERRED_PORT), STOP_SECONDS));
      if (!freedStale) say(`Could not stop the stale service at ${PREFERRED_API}; starting this run's own on another port.`);
    }
  }
  if (verdict && !freedStale) say(`\nRefusing the service at ${PREFERRED_API}: ${verdict.reason}.`);

  if (PINNED_API || !AUTOSTART) {
    const refused =
      verdict &&
      (verdict.olderCode
        ? `the service at ${PREFERRED_API} serves this checkout, but older code — ${verdict.reason}. `
        : `the service at ${PREFERRED_API} cannot be tied to the code under test — ${verdict.reason}. `);
    if (!refused) {
      liveFailure =
        `nothing is serving at ${PREFERRED_API}, so the required check(s) could not run. ` +
        (PINNED_API ? "Start it, or drop --api." : "Start the app or pass --autostart.");
    } else if (PINNED_API) {
      liveFailure =
        refused +
        "--api pins this run to that server, so the check would have measured other code. " +
        "Point --api at this checkout's service, or drop --api and let this run start one.";
    } else {
      liveFailure =
        refused +
        "The required check(s) would have measured other code. Start this checkout's service or pass --autostart.";
    }
    return null;
  }

  say("\nNo service to check this change against is serving — starting one.");
  if (!ensureDependencies(app)) return null;

  // Prefer the requested port; step past it when something else already holds it, rather
  // than racing for a bind that is never going to succeed. A foreign service that just
  // answered there is proof enough that the port is taken, whatever the probe says.
  const candidates = await freePorts(existing && !freedStale ? PREFERRED_PORT + 1 : PREFERRED_PORT, 3);
  if (candidates.length === 0) {
    liveFailure = `no free port was found near :${PREFERRED_PORT} to start this checkout's service on.`;
    return null;
  }
  const tried = [];
  for (const port of candidates) {
    tried.push(port);
    const outcome = await startOwnService(app, port);
    if (outcome === "up") return { api: `http://localhost:${port}`, port };
    await stopOwnService();
    if (outcome === "timeout") {
      liveFailure =
        `this checkout's service did not come up on :${port}, so the required check(s) ` +
        `could not run. See ${join(RUNS_DIR, `dev-service-${port}.log`)}.`;
      return null;
    }
    // "taken" — another run won the race for that port. Try the next free one.
  }
  liveFailure = `this checkout's service could not be started on any of :${tried.join(", :")}.`;
  return null;
}

/** Run one check's command and record its result under `name`. */
function runCheck(check, name, values, env = process.env) {
  say(`\n=== ${name}${check.description ? `: ${check.description}` : ""} ===`);
  const outcome = runCommand(fill(check.run, values), { env });
  record(name, outcome.status === 0 ? "pass" : "fail");
}

for (const { check } of demanded.filter((d) => !d.check.needsService)) {
  runCheck(check, check.name, { api: PREFERRED_API, port: PREFERRED_PORT });
}

for (const app of liveApps) {
  // The app is named only where there is another it could be mistaken for.
  const nameOf = (check) => (APPS.length > 1 ? `${check.name} (${app.name})` : check.name);
  const checks = liveDemanded.filter((d) => appsTouched(d.touched, APPS).includes(app)).map((d) => d.check);

  const service = await ensureService(app);
  if (!service) {
    // A required check that could not run is a failure — and so is one that could only be
    // run against somebody else's code. Reporting "verified" for either is exactly the lie
    // this script exists to prevent.
    for (const check of checks) record(nameOf(check), "fail", liveFailure);
    continue;
  }
  for (const check of checks) runCheck(check, nameOf(check), { ...service, app: app.name }, appEnv(app));

  // Every run that starts a service on a fresh port would otherwise strand it, and a growing pile
  // of orphaned servers holding ports is its own problem, so stop what this run started, before
  // the next app's. `--keep-stack` leaves it up for inspection and keeps the record file that names
  // its app, port, pid and checkout, so a later run can tell a leftover of ours from a stranger.
  if (ownService && KEEP_STACK) {
    const { port, pid } = ownService;
    say(
      `\nLeaving the service this run started on :${port} (pid ${pid}), recorded in ` +
        `${recordPath(port)}. Stop it with \`${IS_WINDOWS ? `taskkill /PID ${pid} /T /F` : `kill -- -${pid}`}\`.`,
    );
    ownService = null;
  }
  await stopOwnService();
}

// --- 4. verdict --------------------------------------------------------------------------
const failed = results.filter((r) => r.status === "fail");
const demandedNames = new Set(demanded.map((d) => d.check.name));
const skipped = CHECKS.filter((c) => !demandedNames.has(c.name)).map(
  (c) => `${c.name} (${c.skipNote ?? "the paths it watches were untouched"})`,
);

if (JSON_OUT) {
  console.log(JSON.stringify({ ok: failed.length === 0, results, skipped, changed, gateSteps }, null, 2));
} else {
  console.log(`\n${"=".repeat(70)}`);
  for (const r of results) console.log(`  ${r.status === "pass" ? "✓" : "✗"} ${r.name}`);
  for (const s of skipped) console.log(`  – skipped: ${s}`);
  console.log("=".repeat(70));
  console.log(failed.length === 0 ? "Verified." : `FAILED: ${failed.map((f) => f.name).join(", ")}`);
}

process.exit(failed.length === 0 ? 0 : 1);
