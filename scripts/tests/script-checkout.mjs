/**
 * A throwaway git checkout that runs the real scripts against a stub API.
 *
 * It holds a copy of `scripts/`, apps of its own and a config whose service commands are the ones the
 * repository ships, so a test runs `verify.mjs` and its neighbours as a caller does. Only the API
 * launcher is replaced: the stub picks its app, records itself and answers `/health` as the real one
 * does, with no build. Nothing here depends on the host project's paths.
 */
import { spawn, spawnSync } from "node:child_process";
import { randomInt } from "node:crypto";
import { chmodSync, cpSync, existsSync, mkdirSync, mkdtempSync, readFileSync, realpathSync, rmSync, writeFileSync } from "node:fs";
import { setDefaultAutoSelectFamilyAttemptTimeout } from "node:net";
import { tmpdir } from "node:os";
import { delimiter, dirname, join } from "node:path";
import { setTimeout as sleep } from "node:timers/promises";
import { listProcesses } from "../lib/api-process.mjs";
import { isPortFree } from "../lib/dev-ports.mjs";
import { STACK_RECORD } from "../lib/dev-stack.mjs";
import { IS_WINDOWS, descendantsOf, isAlive } from "../lib/proc.mjs";
import { REPO_ROOT, config } from "../lib/project-config.mjs";

/**
 * How long a connection to one address of `localhost` may take before Node tries the next. The stubs
 * listen on the first address only, where a real API listens on both, so Node's own limit (250 ms on some
 * versions) fails a request on a machine that is merely busy.
 */
const ADDRESS_TIMEOUT_MS = 10_000;
setDefaultAutoSelectFamilyAttemptTimeout(ADDRESS_TIMEOUT_MS);

/** Every stub API that started, one JSON line each: what the clean-up stops and `running()` reads. */
const STUB_LOG = ".agent-runs/stubs.jsonl";

/** `/health` also names the app, which the real API does not do, so a check can say which one it reached. */
const STUB_LAUNCHER = `
import { spawn } from "node:child_process";
import { appendFileSync, existsSync, mkdirSync } from "node:fs";
import { createServer } from "node:http";
import { backendFingerprint, removeApiRecord, writeApiRecord } from "./lib/api-freshness.mjs";
import { scriptArgs } from "./lib/proc.mjs";
import { REPO_ROOT, appArg, selectApp } from "./lib/project-config.mjs";

const app = selectApp(appArg(scriptArgs()));
const port = Number(process.env.PORT);
mkdirSync(".agent-runs", { recursive: true });
const noteStarted = (pid) => appendFileSync(${JSON.stringify(STUB_LOG)}, JSON.stringify({ app: app.name, port, pid }) + "\\n");
noteStarted(process.pid);
writeApiRecord(REPO_ROOT, {
  pid: process.pid, port, app: app.name, repoRoot: REPO_ROOT, watch: false,
  fingerprint: backendFingerprint(REPO_ROOT, app), startedAt: new Date().toISOString(),
});
process.on("exit", () => removeApiRecord(REPO_ROOT, port, process.pid));
console.log(process.env.SERVICE_PREBUILT === "1" ? "starting the build it was given" : "building first");
if (existsSync("die-" + app.name)) {
  console.error("the stub API of " + app.name + " cannot start");
  // \`orphan\` leaves what it ran behind, as a launcher that is killed outright does.
  if (existsSync("orphan")) noteStarted(spawn(process.execPath, ["-e", "setTimeout(() => {}, 60_000)"], { stdio: "ignore" }).pid);
  process.exit(3);
}
// \`slow-exit\` makes it hold its port for a while after it is told to stop, as an API finishing its work does.
// \`no-exit\` makes it ignore being told. With \`disguise\` its command line no longer shows what it is, either,
// as when its pid has passed to another program.
for (const sig of ["SIGINT", "SIGTERM"]) process.on(sig, () => {
  if (existsSync("disguise")) process.title = "other";
  if (existsSync("no-exit")) return;
  setTimeout(() => process.exit(0), existsSync("slow-exit") ? 1500 : 0);
});
const server = createServer((_, res) => {
  res.setHeader("content-type", "application/json");
  res.end(JSON.stringify({ status: "ok", repoRoot: REPO_ROOT, app: app.name }));
});
// \`slow-start\` leaves its port open for another process to take first. \`no-answer\` never listens and
// lives on, as the launcher does while \`dotnet watch\` waits for a failed build or a lost port to be fixed.
if (!existsSync("no-answer")) setTimeout(() => server.listen(port, "localhost", () => console.log("listening")), existsSync("slow-start") ? 2000 : 0);
// Never outlives a test run that was itself killed.
setTimeout(() => process.exit(1), 120_000);
`;

/**
 * `dotnet` for the real launcher: `build` and `run` compile \`Program.cs\` to an API that serves that source and says
 * which file it runs from, and a dll is run as it stands. \`build-fails\` makes the build fail. \`watch\` runs
 * the API as \`run\` does, but ignores SIGTERM and lives on without it, as the real one does on Linux; its pid is in
 * \`watch.pid\`. Asked for \`/needs-restart\`, an API says that an edit takes effect only at startup.
 */
const STUB_DOTNET = `#!/usr/bin/env node
const { spawn } = require("node:child_process");
const { existsSync, mkdirSync, readFileSync, writeFileSync } = require("node:fs");
const { dirname, join } = require("node:path");
const [verb, ...rest] = process.argv.slice(2);
const after = (flag) => rest[rest.indexOf(flag) + 1];
const root = join(__dirname, "..");
function build(source, out) {
  if (existsSync(join(root, "build-fails"))) {
    console.error("Program.cs(1,1): error CS1002: ; expected");
    process.exit(1);
  }
  mkdirSync(out, { recursive: true });
  const text = JSON.stringify(readFileSync(join(source, "Program.cs"), "utf8"));
  writeFileSync(join(out, "Backend.dll"), "const source = " + text + ", root = " + JSON.stringify(root) + ";(" + api + ")();");
}
function api() {
  const port = Number(new URL(process.argv[process.argv.indexOf("--urls") + 1]).port);
  require("node:fs").appendFileSync(root + ${JSON.stringify(`/${STUB_LOG}`)}, JSON.stringify({ app: process.env.EFN_APP, port, pid: process.pid }) + "\\n");
  if (require("node:fs").existsSync(root + "/no-answer")) {
    console.log("starting, and will not answer");
    return setTimeout(() => process.exit(1), 120_000);
  }
  const body = { status: "ok", repoRoot: root, app: process.env.EFN_APP, source, from: __filename, cwd: process.cwd(), domain: process.env.Web__DefaultDomain };
  require("node:http").createServer((req, res) => {
    if (req.url === "/needs-restart") console.log("EFN_HOT_RELOAD_RESTART: a stub edit");
    res.end(JSON.stringify(body));
  }).listen(port, "localhost", () => console.log("listening"));
  setTimeout(() => process.exit(1), 120_000);
}
if (verb === "build") build(dirname(rest[0]), after("-o"));
else if (verb === "run" || verb === "watch") {
  const source = after("--project");
  const out = join(source, "bin/Debug");
  if (!rest.includes("--no-build")) build(source, out);
  const child = spawn(process.execPath, [join(out, "Backend.dll"), "--urls", after("--urls")], { stdio: "inherit" });
  if (verb === "run") child.on("exit", (code) => process.exit(code ?? 1));
  else {
    process.on("SIGTERM", () => {});
    writeFileSync(join(root, "watch.pid"), String(process.pid));
    setTimeout(() => process.exit(1), 120_000);
  }
} else require(verb);
`;

/** The live check: says which app answered, and fails while \`fail-<app>\` exists. */
const LIVE_CHECK = `
import { existsSync } from "node:fs";
const { app } = await (await fetch(process.argv[2] + "/health")).json();
console.log("live check reached " + app);
process.exit(existsSync("fail-" + app) ? 1 : 0);
`;

/** `next dev`: answers every page. */
const STUB_NEXT = `
const server = require("node:http").createServer((_, res) => res.end("page"));
server.listen(Number(process.env.PORT), "localhost", () => console.log("listening"));
setTimeout(() => process.exit(1), 120_000);
`;

/** Where a stub `next` goes, below the folder whose `node_modules` holds it. */
const NEXT_BIN = "node_modules/next/dist/bin/next";

/** The gate: reports the steps listed in `gate-steps` as run and passed, as the real one does. */
const GATE = `
import { existsSync, readFileSync, writeFileSync } from "node:fs";
const steps = existsSync("gate-steps") ? JSON.parse(readFileSync("gate-steps", "utf8")) : [];
writeFileSync(process.env.GATE_REPORT_FILE, JSON.stringify({ steps: steps.map((name) => ({ name, ok: true, seconds: 1 })) }));
`;

/**
 * A dependency that is always up, and says whose settings it was asked with. `probe-silent` makes it
 * pass without a word, `probe-fails` makes it fail and print all the same.
 */
const PROBE = `
import { appendFileSync, existsSync, mkdirSync } from "node:fs";
import { selectApp } from "./scripts/lib/project-config.mjs";
mkdirSync(".agent-runs", { recursive: true });
appendFileSync(".agent-runs/probes.log", selectApp().name + "\\n");
if (!existsSync("probe-silent")) console.log("ready");
process.exit(existsSync("probe-fails") ? 1 : 0);
`;

/**
 * Whether a process is running. One the tests started keeps its pid after it has ended, until this
 * process has read its exit, so a pid that exists is not enough; the process listing leaves it out.
 */
export const isRunning = (pid) => isAlive(pid) && (IS_WINDOWS || listProcesses().some((p) => p.pid === pid));

/** End a process the tests started, with its group when it leads one. */
function killHard(pid) {
  for (const target of IS_WINDOWS ? [pid] : [-pid, pid]) {
    try {
      process.kill(target, "SIGKILL");
    } catch {
      // Gone already, or no group of its own.
    }
  }
}

/**
 * A port nothing holds right now. Below the range systems hand out to whoever asks for any port, and
 * picked at random, so that neither a connection nor another test takes it before its user binds it.
 */
export async function freePort() {
  for (;;) {
    const port = randomInt(10_000, 32_000);
    if (handedOut.has(port)) continue;
    handedOut.add(port);
    if (await isPortFree(port)) return port;
  }
}
const handedOut = new Set();

/** An `apps` entry of the checkout. */
export const appEntry = (name) => ({ name, backend: `apps/${name}/backend`, web: `apps/${name}/web` });

/** A source file of an app's API. */
export const sourceOf = (app) => `${appEntry(app).backend}/Source/Program.cs`;

/** The environment of the developer or agent running the suite must not choose the app, port or config. */
function cleanEnv() {
  const own = /^(GIT_|GATE_|DEV_|LOCAL_API_|AGENTIC_CONFIG$|EFN_APP$|PORT$|SERVICE_PREBUILT$|NODE_TEST_CONTEXT$)/;
  return Object.fromEntries(Object.entries(process.env).filter(([key]) => !own.test(key)));
}

/**
 * Make a checkout, committed on `main`, and remove it with everything it started when the test ends.
 *
 * @param {import("node:test").TestContext} t
 * @param {{ apps?: string[], checks?: object[], launcher?: boolean }} [options] `checks` replaces the one live
 *   check; `launcher` keeps the real `serve-api.mjs`, over a stub `dotnet` that Windows cannot start
 */
export async function scriptCheckout(t, { apps = ["alpha", "beta"], checks, launcher = false } = {}) {
  const root = realpathSync(mkdtempSync(join(tmpdir(), "efn-scripts-")));
  const env = { ...cleanEnv(), LOCAL_API_WAIT_SECONDS: "20" };
  env.NODE_OPTIONS = `${env.NODE_OPTIONS ?? ""} --network-family-autoselection-attempt-timeout=${ADDRESS_TIMEOUT_MS}`.trim();
  if (launcher) env.PATH = `${join(root, "bin")}${delimiter}${env.PATH}`;
  const port = await freePort();

  const write = (path, text) => {
    mkdirSync(dirname(join(root, path)), { recursive: true });
    writeFileSync(join(root, path), text);
  };
  const git = (...args) => {
    const res = spawnSync("git", ["-c", "user.name=t", "-c", "user.email=t@example.com", "-c", "commit.gpgsign=false", ...args], {
      cwd: root,
      env,
      encoding: "utf8",
    });
    if (res.status !== 0) throw new Error(`git ${args.join(" ")} failed: ${res.stderr}`);
  };

  /** Every stub API that was started, in order, as `{ app, port, pid }`. */
  const started = () =>
    existsSync(join(root, STUB_LOG))
      ? readFileSync(join(root, STUB_LOG), "utf8").trim().split("\n").map((line) => JSON.parse(line))
      : [];
  /** The stub APIs alive now, as `{ app, port, pid }`. */
  const running = () => started().filter((s) => isRunning(s.pid));

  /** Every process the tests or a stack started directly; each leads a group of its own. */
  const spawned = new Set();
  /** What `.agent-runs/stack.json` says now, or null. */
  const stackRecord = () => {
    const path = join(root, STACK_RECORD);
    return existsSync(path) ? JSON.parse(readFileSync(path, "utf8")) : null;
  };
  const noteStack = () => Object.values(stackRecord()?.pids ?? {}).forEach((pid) => spawned.add(pid));

  const children = new Set();
  /** Run a command from the checkout to its end, with `extraEnv` on top of the clean environment. */
  const runWith = (extraEnv, ...args) =>
    new Promise((resolve, reject) => {
      const child = spawn(process.execPath, args, { cwd: root, env: { ...env, ...extraEnv } });
      children.add(child);
      let output = "";
      const said = { stdout: "", stderr: "" };
      for (const name of ["stdout", "stderr"]) {
        child[name].on("data", (d) => {
          output += d;
          said[name] += d;
        });
      }
      child.once("error", reject);
      child.once("close", (code) => {
        children.delete(child);
        resolve({ code, output, ...said });
      });
    });
  const run = (...args) => runWith({}, ...args);

  const devRuns = [];
  /** Every process below a running `pnpm dev`, noted so that it is stopped even if the command leaves it. */
  const noteDevTree = (run) => {
    for (const pid of descendantsOf(listProcesses().map((p) => [p.pid, p.ppid]), run.pid)) {
      run.tree.add(pid);
      spawned.add(pid);
    }
  };

  // A stack looks for ports from these up, so two tests at once do not look in the same place.
  const stackEnv = { DEV_PROXY_PORT: String(await freePort()), DEV_WEB_PORT: String(await freePort()), DEV_API_PORT: String(await freePort()) };

  t.after(async () => {
    for (const run of devRuns) if (run.exitCode() === null) noteDevTree(run);
    for (const child of children) child.kill("SIGKILL");
    for (const { pid } of running()) process.kill(pid, "SIGKILL");
    // Only what was seen in this checkout's own record or spawned here; a test that records a foreign pid spawned it.
    noteStack();
    for (const pid of spawned) if (isRunning(pid)) killHard(pid);
    for (let i = 0; i < 50 && running().length > 0; i++) await sleep(100);
    rmSync(root, { recursive: true, force: true, maxRetries: 10, retryDelay: 100 });
  });

  cpSync(join(REPO_ROOT, "scripts"), join(root, "scripts"), { recursive: true, filter: (from) => from !== join(REPO_ROOT, "scripts", "tests") });
  if (launcher) {
    write("bin/dotnet", STUB_DOTNET);
    chmodSync(join(root, "bin/dotnet"), 0o755);
    for (const app of apps) write(`${appEntry(app).backend}/Source/Backend.csproj`, "<Project />\n");
  } else {
    write("scripts/serve-api.mjs", STUB_LAUNCHER);
  }
  write("live-check.mjs", LIVE_CHECK);
  write("gate.mjs", GATE);
  write("probe.mjs", PROBE);
  write(".gitignore", ".agent-runs/\n**/Source/bin/\n");
  write("package.json", "{}\n");
  for (const app of apps) write(sourceOf(app), "// first\n");
  write(
    "agentic.config.json",
    JSON.stringify({
      apps: apps.map(appEntry),
      verify: {
        gate: "node gate.mjs",
        checks: checks ?? [{ name: "live", when: ["/backend/Source/", "^shared/"], run: "node live-check.mjs {{api}}", needsService: true }],
        service: {
          ...config.verify.service,
          dependsOn: [{ name: "database", healthyWhen: "node probe.mjs" }],
        },
      },
    }),
  );
  git("init", "-q", "-b", "main");
  git("add", ".");
  git("commit", "-q", "-m", "x");

  return {
    root,
    port,
    write,
    git,
    run,
    runWith,
    started,
    running,
    /** Change an app's API source, so a diff reaches it and an API started earlier is stale. */
    edit: (app) => write(sourceOf(app), `// edited ${process.hrtime.bigint()}\n`),
    verify: (...args) => run("scripts/verify.mjs", "--port", String(port), ...args),
    verifyWith: (extraEnv, ...args) => runWith(extraEnv, "scripts/verify.mjs", "--port", String(port), ...args),
    /** Run `local-api <command>` for `app` on the checkout's port; a `--port` in `args` replaces it. */
    localApi: (command, app, args = [], extraEnv = {}) =>
      runWith(extraEnv, "scripts/local-api.mjs", command, "--app", app, ...(args.includes("--port") ? [] : ["--port", String(port)]), ...args),
    /** Put a stub `next` in the `node_modules` below `dir`. */
    addNext: (dir) => write(`${dir}/${NEXT_BIN}`, STUB_NEXT),
    stackRecord,
    /** Record these pids as the running stack, as `stack up` would. */
    recordStack: (app, pids, ports = {}) =>
      write(STACK_RECORD, JSON.stringify({ app, repoRoot: root, ports, pids, urls: [], logs: {}, startedAt: new Date().toISOString() })),
    /** Run `stack <args>`; every process it records is stopped when the test ends. */
    async stack(args, extraEnv = {}) {
      noteStack();
      const result = await runWith({ ...stackEnv, ...extraEnv }, "scripts/stack.mjs", ...args);
      noteStack();
      return result;
    },
    /** Start a node process in a group of its own, as a stack does, and wait until it prints, which a server does once it listens. */
    async spawnNode(args, { cwd = ".", extraEnv = {} } = {}) {
      const child = spawn(process.execPath, args, {
        cwd: join(root, cwd),
        env: { ...env, ...extraEnv },
        detached: true,
        windowsHide: true,
        stdio: ["ignore", "pipe", "pipe"],
      });
      spawned.add(child.pid);
      let printed = false;
      let errors = "";
      child.stderr.on("data", (d) => (errors += d));
      child.stdout.on("data", () => (printed = true));
      for (let i = 0; i < 100 && child.exitCode === null; i++) {
        if (printed) return child.pid;
        await sleep(100);
      }
      throw new Error(`node ${args.join(" ")} did not start (exit ${child.exitCode ?? child.signalCode}): ${errors}`);
    },
    /**
     * Run `pnpm dev` for `app` on the checkout's port, its services up and its web app a stub `next`.
     * It runs on: wait for a line with `until`, for its end with `ended`, and end it with `interrupt`.
     */
    dev(app, extraEnv = {}) {
      const { web } = appEntry(app);
      for (const probe of ["pg-ready", "redis-ready"]) write(`scripts/${probe}.mjs`, 'console.log("ready localhost:1");\n');
      write(`${web}/${NEXT_BIN}`, STUB_NEXT);
      write(`${web}/package.json`, JSON.stringify({ scripts: { dev: `node ${NEXT_BIN}` } }));
      const child = spawn(process.execPath, ["scripts/dev.mjs", "--no-docker", "--app", app], {
        cwd: root,
        env: { ...env, ...stackEnv, DEV_API_PORT: String(port), ...extraEnv },
        stdio: ["ignore", "pipe", "pipe"],
      });
      children.add(child);
      let output = "";
      for (const stream of [child.stdout, child.stderr]) stream.on("data", (d) => (output += d));
      const ended = new Promise((resolve) => child.once("close", resolve));
      const run = { pid: child.pid, tree: new Set(), exitCode: () => child.exitCode };
      devRuns.push(run);
      return {
        ended,
        output: () => output,
        interrupt: () => child.kill("SIGINT"),
        /** Wait until it has printed `pattern`, and note the processes it runs by then. */
        async until(pattern) {
          for (let i = 0; i < 300 && !pattern.test(output) && child.exitCode === null; i++) await sleep(100);
          if (!pattern.test(output)) throw new Error(`pnpm dev did not print ${pattern}:\n${output}`);
          noteDevTree(run);
        },
        /** What it started and is still running, once that had time to stop. */
        async left() {
          const still = () => [...run.tree].filter(isRunning);
          for (let i = 0; i < 50 && still().length > 0; i++) await sleep(100);
          return still();
        },
        /** How many processes it was seen to run. */
        seen: () => run.tree.size,
      };
    },
    /** The apps whose settings the dependency was probed with, in order. */
    probed: () => (existsSync(join(root, ".agent-runs/probes.log")) ? readFileSync(join(root, ".agent-runs/probes.log"), "utf8").trim().split("\n") : []),
    /** Start an app's API as a developer would, and wait until it answers. */
    async startApi(app, at = port) {
      const child = spawn(process.execPath, ["scripts/serve-api.mjs"], {
        cwd: root,
        env: { ...env, EFN_APP: app, PORT: String(at) },
        stdio: "ignore",
      });
      for (let i = 0; i < 100; i++) {
        const health = await fetch(`http://localhost:${at}/health`).then((r) => r.json(), () => null);
        if (health?.app === app && health.repoRoot === root) return { app, port: at, pid: child.pid };
        await sleep(100);
      }
      throw new Error(`the stub API of ${app} did not answer on :${at}`);
    },
  };
}
