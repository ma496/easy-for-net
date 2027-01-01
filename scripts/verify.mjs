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
 * A check that needs the local API runs once for every app (`apps`) the change touches, one app
 * after the other, each against that app's own. A failure in one does not stop the next.
 *
 * How a local API is found, started and stopped is `verify.service` in the config: an `up` command
 * that prints where it is, and a `down` command that stops one `up` started.
 */
import { spawnSync } from "node:child_process";
import { mkdirSync, rmSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

import { devApiPort } from "./lib/dev-ports.mjs";
import { appsTouched, workingTreePaths } from "./lib/changed-paths.mjs";
import { gateBuilt, readGateReport, stepTimings } from "./lib/gate-report.mjs";
import { runCommandSync, scriptArgs, spawnCommand } from "./lib/proc.mjs";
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

// An explicit --api names one specific address. Relocating away from it, or starting another, would
// silently ignore the operator, so an app whose local API is not there is a failure rather than a move.
const PINNED_API = argv.includes("--api") ? argOf("api", "").replace(/\/$/, "") : null;

// A *preference*, not a guarantee: `up` moves to another port when something else holds this one.
// DEV_API_PORT, from the environment or the root .env, is where `pnpm dev` puts this checkout's API,
// so that is where an API worth adopting would be.
const PREFERRED_PORT = (() => {
  try {
    return Number(argOf("port", devApiPort({ root: ROOT, fallback: SERVICE?.port ?? 3000 })));
  } catch (err) {
    console.error(`verify: ${err.message}`);
    process.exit(1);
  }
})();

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
const RUNS_DIR = join(process.cwd(), ".agent-runs");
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

/**
 * Run one of the `verify.service` commands for `app`. Its output is shown as it comes, except under --json.
 *
 * @returns {Promise<{ ok: boolean, stdout: string, reason: string }>} `reason` is the last line it wrote
 *   on stderr, which for a failure says why.
 */
function runLocalApiCommand(command, app) {
  return new Promise((resolve) => {
    const child = spawnCommand(command, {
      env: { ...appEnv(app), ...(SERVICE_PREBUILT ? { SERVICE_PREBUILT: "1" } : {}) },
      stdio: ["ignore", "pipe", "pipe"],
    });
    const said = { stdout: "", stderr: "" };
    for (const name of ["stdout", "stderr"]) {
      child[name].setEncoding("utf8").on("data", (text) => {
        said[name] += text;
        if (name === "stderr" && !JSON_OUT) process.stderr.write(text);
      });
    }
    child.once("error", (err) => resolve({ ok: false, stdout: "", reason: err.message }));
    child.once("close", (code) =>
      resolve({ ok: code === 0, stdout: said.stdout, reason: said.stderr.trim().split(/\r?\n/).at(-1) || `\`${command}\` exited ${code}` }),
    );
  });
}

/**
 * Find or start a local API that is provably that of `app` in this checkout: the configured `up`, which
 * exits 0 only for one, and says on stdout where it is and whether it started it. Without --autostart
 * it may only adopt, and --api names the one address it may adopt from.
 *
 * @returns {Promise<{ api: string, port: number, started: boolean } | { failure: string }>}
 */
async function findLocalApi(app) {
  if (!SERVICE?.up || !SERVICE.down) {
    return {
      failure:
        "a check needs the app running, but `verify.service` in agentic.config.json does not name the `up` and " +
        "`down` commands, so nothing knows how to start it.",
    };
  }
  const limit = PINNED_API !== null ? ` --url "${PINNED_API}"` : AUTOSTART ? "" : " --adopt-only";
  const { ok, stdout, reason } = await runLocalApiCommand(fill(SERVICE.up, { app: app.name, port: PREFERRED_PORT }) + limit, app);
  if (!ok) {
    const advice = PINNED_API !== null ? " Start this app there, or drop --api." : AUTOSTART ? "" : " Start the app or pass --autostart.";
    return { failure: `the required check(s) could not run: ${reason}${advice}` };
  }
  try {
    const { url, port, started } = JSON.parse(stdout);
    if (url && port) return { api: url, port, started: started === true };
  } catch {
    // Said below.
  }
  return { failure: "the required check(s) could not run: `verify.service.up` did not say where the local API is." };
}

/** Run one check's command and record its result under `name`. */
function runCheck(check, name, values, env = process.env) {
  say(`\n=== ${name}${check.description ? `: ${check.description}` : ""} ===`);
  const outcome = runCommand(fill(check.run, values), { env });
  record(name, outcome.status === 0 ? "pass" : "fail");
}

for (const { check } of demanded.filter((d) => !d.check.needsService)) {
  runCheck(check, check.name, { api: PINNED_API ?? `http://localhost:${PREFERRED_PORT}`, port: PREFERRED_PORT });
}

for (const app of liveApps) {
  // The app is named only where there is another it could be mistaken for.
  const named = (name) => (APPS.length > 1 ? `${name} (${app.name})` : name);
  const checks = liveDemanded.filter((d) => appsTouched(d.touched, APPS).includes(app)).map((d) => d.check);

  const { failure, started, ...localApi } = await findLocalApi(app);
  if (failure) {
    // A required check that could not run is a failure — and so is one that could only be
    // run against somebody else's code. Reporting "verified" for either is exactly the lie
    // this script exists to prevent.
    for (const check of checks) record(named(check.name), "fail", failure);
    continue;
  }
  for (const check of checks) runCheck(check, named(check.name), { ...localApi, app: app.name }, appEnv(app));

  // Only what this run started is stopped, and before the next app's turn: every run would otherwise
  // strand a local API holding its port. One that will not stop is as much a failure as a failed check.
  if (!started) continue;
  const down = fill(SERVICE.down, { app: app.name, port: localApi.port });
  if (KEEP_STACK) {
    say(`\nLeaving the local API this run started at ${localApi.api}. Stop it with \`${down}\`.`);
    continue;
  }
  const stopped = await runLocalApiCommand(down, app);
  if (!stopped.ok) record(named("stop the local API"), "fail", stopped.reason);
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
