#!/usr/bin/env node
/**
 * Start the API on $PORT, as the Development environment. lib/local-api.mjs runs it for a live check.
 *
 *   PORT=5100 node scripts/serve-api.mjs           # a plain `dotnet run` of the build it starts with
 *   node scripts/serve-api.mjs --watch             # under `dotnet watch` — what `pnpm dev` runs
 *
 *   node scripts/serve-api.mjs --build-to <folder>  # built into that folder and run from it
 *
 * Without PORT it takes DEV_API_PORT (the environment, then the root .env), then 5000, as `pnpm dev` does.
 *
 * The launch profile is skipped on purpose: it pins the URL to :5000, and a live check that
 * starts its own service on a free port must actually get that port. The environment is set
 * here instead of by the profile, so the API still boots with its Development settings.
 *
 * `--build-to` is how lib/local-api.mjs starts an API while another holds the app's usual `bin/`. The
 * build shares `obj/`, which a running API does not lock, and always runs: `SERVICE_PREBUILT` speaks of
 * the usual `bin/`. The API runs in the project folder, so its content root, settings and uploads are
 * the ones `dotnet run` uses.
 *
 * `--watch` is for a developer's interactive session only; verify, the gate and the
 * browser-check stack run the plain command, so what they check is one fixed build. Under it:
 *
 * - An edit hot reload can apply reaches the running API at once.
 * - An edit it cannot apply (a rude edit: a changed signature, a new base type, a project file)
 *   makes `dotnet watch` rebuild and restart the API by itself — `--non-interactive` is what
 *   stops it asking first, and nothing could answer, since stdin is not a terminal here.
 * - An edit it can apply but that would change nothing — code that runs only while the host
 *   starts, such as a feature's `AddServices` or an endpoint's `Configure` — is reported by the
 *   API's own hot-reload handler (`EFN_HOT_RELOAD_RESTART:`, lib/watch-output.mjs), and this
 *   launcher restarts `dotnet watch` itself.
 * - No browser is opened.
 *
 * Either way the API is recorded in `.agent-runs/api-<port>.json` (lib/api-freshness.mjs): its pid
 * — this launcher's, which owns the whole tree — its port and a fingerprint of the backend source
 * it serves, so a script that would adopt it later can tell whether the source has moved on since.
 * Under `--watch` the fingerprint follows the API: taken when `dotnet watch` starts applying an edit
 * or building, recorded once that has succeeded. The record goes when this launcher exits.
 */
import { readdirSync, realpathSync } from "node:fs";
import { join, resolve } from "node:path";
import { backendFingerprint, removeApiRecord, writeApiRecord } from "./lib/api-freshness.mjs";
import { devApiPort, refuseBlockedPort } from "./lib/dev-ports.mjs";
import { stopTrees } from "./lib/local-api.mjs";
import { spawnPortable, scriptArgs } from "./lib/proc.mjs";
import { REPO_ROOT, appArg, selectApp } from "./lib/project-config.mjs";
import { restartReason, watchLineEvent } from "./lib/watch-output.mjs";

const args = scriptArgs();
const port = (() => {
  try {
    if (!process.env.PORT) return devApiPort({ root: REPO_ROOT });
    refuseBlockedPort(Number(process.env.PORT), `PORT=${process.env.PORT}`);
    return Number(process.env.PORT);
  } catch (err) {
    console.error(`serve-api: ${err.message}`);
    process.exit(1);
  }
})();
// Which app's API: `--app <name>`, else EFN_APP, else the first in agentic.config.json `apps`.
const app = selectApp(appArg(args));
// A flag only, never an inherited environment variable, so verify and the stack always get the plain run.
const WATCH = args.includes("--watch");
// Set by verify when its gate has just built the solution: compiling it again here only adds
// tens of seconds to every live check. Anything else — a developer, a gate that skipped the
// build — leaves `dotnet run` to build as usual.
const prebuilt = !WATCH && process.env.SERVICE_PREBUILT === "1" ? ["--no-build"] : [];
const buildTo = args.includes("--build-to") ? resolve(args[args.indexOf("--build-to") + 1]) : null;
const project = join(REPO_ROOT, app.backend, "Source");
const urls = ["--urls", `http://localhost:${port}`];
const dotnetArgs = WATCH
  ? ["watch", "--project", project, "--non-interactive", "--no-launch-profile", ...urls]
  : ["run", "--project", project, ...prebuilt, "--no-launch-profile", ...urls];
const env = {
  ...process.env,
  ASPNETCORE_ENVIRONMENT: process.env.ASPNETCORE_ENVIRONMENT || "Development",
  ...(WATCH
    ? {
        // A rude edit restarts the API with no question asked (older SDKs read this; newer ones
        // take --non-interactive), no browser is opened, and the lines read below stay plain.
        DOTNET_WATCH_RESTART_ON_RUDE_EDIT: "1",
        DOTNET_WATCH_SUPPRESS_LAUNCH_BROWSER: "1",
        DOTNET_WATCH_SUPPRESS_EMOJIS: "1",
      }
    : {}),
};

const repoRoot = (() => {
  try {
    return realpathSync(REPO_ROOT);
  } catch {
    return resolve(REPO_ROOT);
  }
})();
const record = (fingerprint) =>
  writeApiRecord(REPO_ROOT, { pid: process.pid, port, app: app.name, repoRoot, watch: WATCH, fingerprint, startedAt: new Date().toISOString() });
process.on("exit", () => removeApiRecord(REPO_ROOT, port, process.pid));

let child = null;
let stopping = false;
let restarting = false;
// The fingerprint taken when dotnet watch began applying an edit or building; recorded on success.
let pending = null;

/**
 * Start (or start again) the dotnet process. The fingerprint is taken before it builds: an edit
 * made while it builds may or may not be in the build, so it reads as stale — the safe side.
 */
function start() {
  record(backendFingerprint(REPO_ROOT, app));
  const self = spawnPortable("dotnet", dotnetArgs, {
    cwd: REPO_ROOT,
    stdio: WATCH ? ["ignore", "pipe", "pipe"] : "inherit",
    env,
  });
  child = self;
  if (WATCH) {
    // A host being replaced may still flush a line or two; only the current one's speak for the record.
    const fromSelf = (line) => child === self && onLine(line);
    forward(self.stdout, process.stdout, fromSelf);
    forward(self.stderr, process.stderr, fromSelf);
  }
  self.on("exit", (code) => {
    // A host stopped to be restarted is not this launcher ending: only the current one's exit is.
    if (restarting || child !== self) return;
    process.exit(code ?? 1);
  });
}

/** React to what one line of dotnet watch (or the API) output says happened. */
function onLine(line) {
  switch (watchLineEvent(line)) {
    case "files-changed":
    case "build-started":
      pending = backendFingerprint(REPO_ROOT, app);
      break;
    case "hot-reload-succeeded":
    case "build-succeeded":
      if (pending) record(pending);
      pending = null;
      break;
    case "restart-required":
      restart(restartReason(line));
      break;
  }
}

/**
 * Stop dotnet watch with the API under it, and start it again: the edit needs a fresh host. Both must have
 * gone first, for the new one needs the port and the bin/ they hold.
 */
async function restart(reason) {
  if (restarting) return;
  restarting = true;
  console.log(`serve-api: restarting the API — hot reload applied an edit that takes effect only at startup${reason ? `: ${reason}` : ""}.`);
  const left = await stopTrees([child.pid]);
  if (stopping) process.exit(0);
  if (left.length > 0) console.error(`serve-api: still running: ${left.join(", ")}. The API may not start beside it; stop it by hand.`);
  restarting = false;
  pending = null;
  start();
}

/** Copy a stream through unchanged, handing each complete line to `onLine` as it passes. */
function forward(from, to, lineHandler) {
  let buffered = "";
  from.setEncoding("utf8");
  from.on("data", (chunk) => {
    to.write(chunk);
    const lines = (buffered + chunk).split(/\r?\n/);
    buffered = lines.pop();
    for (const l of lines) lineHandler(l);
  });
  from.on("end", () => {
    if (buffered) lineHandler(buffered);
  });
}

/** Build the API into `buildTo`, then run it from there. What `dotnet build` prints is in this launcher's output. */
function startSeparate() {
  // Taken before the build, for the reason `start` gives.
  record(backendFingerprint(REPO_ROOT, app));
  const csproj = readdirSync(project).find((f) => f.endsWith(".csproj"));
  if (!csproj) {
    console.error(`serve-api: no project file in ${project}.`);
    process.exit(1);
  }
  child = spawnPortable("dotnet", ["build", join(project, csproj), "-o", buildTo, "--nologo", "-v", "quiet"], { cwd: REPO_ROOT, stdio: "inherit", env });
  child.on("exit", (built) => {
    if (built !== 0 || stopping) {
      if (!stopping) console.error("serve-api: the API did not build.");
      process.exit(built || 1);
    }
    child = spawnPortable("dotnet", [join(buildTo, csproj.replace(/\.csproj$/, ".dll")), ...urls], { cwd: project, stdio: "inherit", env });
    child.on("exit", (code) => process.exit(code ?? 1));
  });
}

if (buildTo) startSeparate();
else start();
for (const sig of ["SIGINT", "SIGTERM"]) {
  process.on(sig, () => {
    stopping = true;
    child?.kill(sig);
  });
}
