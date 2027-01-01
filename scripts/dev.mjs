#!/usr/bin/env node
/**
 * Run the whole app for development with one command: services, API and web app.
 *
 *   pnpm dev                      # PostgreSQL + Redis, the API on :5000, next dev on :3001, the proxy on :3000
 *   pnpm dev --no-docker          # use the PostgreSQL and Redis you already run
 *   pnpm dev --api-only           # services + API, no web app and no proxy
 *   pnpm dev --web-only           # the web app and the proxy, against an API started elsewhere on DEV_API_PORT
 *   pnpm dev --no-watch           # the API as a plain `dotnet run` of the build it starts with
 *   pnpm dev --app <name>         # which app of agentic.config.json `apps` (default: the first)
 *
 * The three ports are DEV_API_PORT, DEV_WEB_PORT and DEV_PROXY_PORT, from the environment or the root
 * .env, defaulting to 5000, 3001 and 3000 (lib/dev-ports.mjs). Each is checked before anything
 * starts, and one something else holds is refused with who holds it and a free port to move to:
 * on Windows and macOS a loopback bind succeeds beside another app's wildcard listener, so without
 * the check this app would quietly hide that one at the same address. The API is told the proxy's
 * port for its Web origins (Web__DefaultDomain, …), so links it builds name the address the
 * browser actually opens.
 *
 * The browser opens the proxy (dev-proxy.mjs), never next dev directly: it is the one origin that
 * serves both the pages and the API's /api, /hubs, /hangfire and /health, as docker/Caddyfile does in
 * production, so the web app calls the API as the relative `/api` on whatever host it was opened on
 * (`app.localhost`, `default.localhost`, …), each host with its own cookies. That is also why
 * --web-only starts the proxy: without it the pages would have no API to reach.
 *
 * 1. Probes PostgreSQL and Redis (pg-ready.mjs, redis-ready.mjs). When either is down it runs
 *    `docker compose up -d --wait` on docker-compose.yml and waits for both to answer. A port
 *    another server already holds is named, with how to move off it (DEV_POSTGRES_PORT /
 *    DEV_REDIS_PORT in .env and the connection strings); a service that answers but is not this
 *    project's container (a PostgreSQL installed on the machine) is warned about, not used silently.
 * 2. Stops an API already running from this checkout, which would hold the port and lock bin/,
 *    then refuses any of the three ports that something else still holds.
 * 3. Installs the web app's packages when node_modules is missing.
 * 4. Starts the API (serve-api.mjs --watch, Development: under `dotnet watch`, which applies an edit
 *    it can hot-apply and rebuilds and restarts the API by itself on one it cannot; `--no-watch`
 *    runs the plain `dotnet run` instead) and the proxy, waits until /health proves that the API
 *    answering is this one (lib/local-api.mjs `waitForApi`), then starts `next dev` on DEV_WEB_PORT —
 *    told to call the API as `/api` from the browser and as API_INTERNAL_URL (the API on loopback)
 *    from its own server — with each line prefixed by where it came from. When something else answers
 *    on the API's port instead (another checkout's API, another app's), it says what, stops everything
 *    and exits 1. Ctrl+C, or any one process exiting, stops them all, and forces after 5 seconds what
 *    ignores it, as `dotnet watch` does on Linux. The containers are left running;
 *    `docker compose down` stops them.
 */
import { once } from "node:events";
import { existsSync, mkdirSync, rmSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { removeApiRecord } from "./lib/api-freshness.mjs";
import { DEV_PORTS, describePortHolder, isPortFree, knownHolderHint, nextFreePort, readDevPorts, readWebSettings, webOriginOverrides } from "./lib/dev-ports.mjs";
import { DEV_RUN_DIR, devRunRecordName, webEnv } from "./lib/dev-stack.mjs";
import { processesOrNone, stopTrees, waitForApi } from "./lib/local-api.mjs";
import { hasExecutable, IS_WINDOWS, runSync, sleepSync, spawnPortable, scriptArgs } from "./lib/proc.mjs";
import { REPO_ROOT, appArg, positiveInt, selectApp } from "./lib/project-config.mjs";
import { linkSkills } from "./link-skills.mjs";

const args = scriptArgs();
const APP = selectApp(appArg(args));
// Every child — serve-api.mjs, the readiness probes, stop-api — reads the app from here.
process.env.EFN_APP = APP.name;
const NO_DOCKER = args.includes("--no-docker");
const API_ONLY = args.includes("--api-only");
const WEB_ONLY = args.includes("--web-only");
const NO_WATCH = args.includes("--no-watch");
const WEB = join(REPO_ROOT, APP.web);
/**
 * The proxy is the address the browser opens; next dev sits behind it. Production's Caddy serves the
 * same shape. A PORT already in the environment still moves the API, as it always has, unless
 * DEV_API_PORT says otherwise.
 */
const PORTS = (() => {
  try {
    const env = process.env.PORT && !process.env.DEV_API_PORT ? { ...process.env, DEV_API_PORT: process.env.PORT } : process.env;
    return readDevPorts({ env, root: REPO_ROOT });
  } catch (err) {
    fail(err.message);
  }
})();
const API_PORT = String(PORTS.api);
const PROXY_PORT = String(PORTS.proxy);
const WEB_PORT = String(PORTS.web);
/**
 * How long the web app waits for the API to answer before starting regardless. Longer than other
 * callers wait: a first run builds the API and migrates the database, and a build that fails is
 * fixed while this waits. LOCAL_API_WAIT_SECONDS shortens it, for the tests.
 */
const API_WAIT_SECONDS = positiveInt(process.env.LOCAL_API_WAIT_SECONDS, 600, "LOCAL_API_WAIT_SECONDS");
/**
 * The two services, each with the probe that reads its address from the connection string, the
 * Compose service and container port that serve it, and the .env variable that moves its host port.
 */
const SERVICES = [
  { name: "PostgreSQL", probe: "pg-ready.mjs", service: "postgres", containerPort: 5432, portVariable: "DEV_POSTGRES_PORT" },
  { name: "Redis", probe: "redis-ready.mjs", service: "redis", containerPort: 6379, portVariable: "DEV_REDIS_PORT" },
];
const PORT_ADVICE =
  "set {variable} in the root .env to a free port and the same port in the connection strings of " +
  `${APP.backend}/Source/appsettings.Development.json and appsettings.Testing.json`;

if (args.includes("--help")) {
  console.log("usage: pnpm dev [-- --no-docker] [-- --api-only | --web-only] [-- --no-watch] [-- --app <name>]");
  console.log("ports: DEV_PROXY_PORT (3000), DEV_WEB_PORT (3001), DEV_API_PORT (5000), from the environment or the root .env");
  process.exit(0);
}
if (API_ONLY && WEB_ONLY) fail("--api-only and --web-only cannot be used together.");
try {
  linkSkills(REPO_ROOT);
} catch (err) {
  // Claude Code would miss the skills; the app runs without them.
  console.log(`dev: ${err.message}`);
}

if (!WEB_ONLY) {
  ensureServices();
  runSync("node", [join(REPO_ROOT, "scripts", "stop-api.mjs")], { cwd: REPO_ROOT, stdio: "inherit" });
  if (!existsSync(join(REPO_ROOT, APP.backend, "Source", "Migrations"))) {
    console.log(
      "dev: no migrations yet — run `dotnet tool restore` and " +
        `\`dotnet ef migrations add Initial --project ${APP.backend}/Source\` first, or the API cannot create its database.`,
    );
  }
}
await ensurePortsFree();
if (!API_ONLY && !hasExecutable("pnpm")) {
  fail("pnpm is not on the PATH: the web app is installed and run with pnpm 10 (`npm install -g pnpm`, or `corepack enable`).");
}
if (!API_ONLY && !existsSync(join(WEB, "node_modules"))) {
  console.log("dev: installing the web app's packages…");
  if (runSync("pnpm", ["install"], { cwd: WEB, stdio: "inherit" }).status !== 0) fail("pnpm install failed.");
}

// pnpm starts this script by a relative path, so nothing in its command line says which checkout
// it belongs to. The record says so for `pnpm stop` (scripts/stop-app.mjs), and goes when it exits.
const RUN_RECORD = join(REPO_ROOT, DEV_RUN_DIR, devRunRecordName(process.pid));
mkdirSync(join(REPO_ROOT, DEV_RUN_DIR), { recursive: true });
writeFileSync(RUN_RECORD, JSON.stringify({ pid: process.pid, repoRoot: REPO_ROOT, app: APP.name, startedAt: new Date().toISOString() }));
process.on("exit", () => rmSync(RUN_RECORD, { force: true }));

const children = [];
/** The stop in progress, once one is; it ends in this process exiting, so it never resolves. */
let stopping = null;
for (const sig of ["SIGINT", "SIGTERM"]) process.on(sig, () => stopAll(0));
if (!WEB_ONLY) {
  children.push(
    // Under `dotnet watch` unless --no-watch: an edit reaches the running API without a restart by
    // hand. Only this interactive session watches; verify and the stack run one fixed build.
    start("api", "node", [join(REPO_ROOT, "scripts", "serve-api.mjs"), ...(NO_WATCH ? [] : ["--watch"])], {
      cwd: REPO_ROOT,
      // The Web origins name the proxy's port, so an emailed link or a CORS origin is the address the
      // browser opens; when DEV_PROXY_PORT moves the proxy they are moved with it.
      env: { PORT: API_PORT, ...webOriginOverrides(readWebSettings({ root: REPO_ROOT, backend: APP.backend }), PORTS.proxy) },
    }),
  );
}
if (!API_ONLY) {
  // The proxy needs neither upstream to be up: until one answers, its paths answer 502.
  children.push(
    start(
      "proxy",
      "node",
      [join(REPO_ROOT, "scripts", "dev-proxy.mjs"), "--port", PROXY_PORT, "--api", API_PORT, "--web", WEB_PORT],
      { cwd: REPO_ROOT },
    ),
  );
}
// The web app renders its pages from the API (translations, session), so a page opened while the
// API is still building answers "service unavailable". Start it only once the API answers.
if (!WEB_ONLY && !API_ONLY) await apiAnswers(children[0]);
if (!API_ONLY) {
  children.push(
    start("web", "pnpm", ["dev"], {
      cwd: WEB,
      // Set here rather than left to .env.development, so a copy written before the proxy existed
      // (an absolute NEXT_PUBLIC_API_URL) cannot send the browser around it; a value already in the
      // environment still wins. `pnpm stack` builds the same environment (lib/dev-stack.mjs).
      env: webEnv({ webPort: WEB_PORT, proxyPort: PROXY_PORT, apiPort: API_PORT, env: process.env }),
    }),
  );
}

console.log(
  [
    !WEB_ONLY &&
      `dev: API  http://localhost:${API_PORT}  (Swagger at /swagger)${NO_WATCH ? "" : " — under dotnet watch: an edit is applied, or restarts it"}`,
    !API_ONLY && `dev: web  ${(APP.devHosts ?? ["localhost"]).map((h) => `http://${h}:${PROXY_PORT}`).join("  ")}`,
    !API_ONLY && `dev:      (the proxy on :${PROXY_PORT}; next dev itself is on :${WEB_PORT})`,
    "dev: Ctrl+C stops everything.",
  ]
    .filter(Boolean)
    .join("\n"),
);

/**
 * Refuse to start when something else holds a port this run is about to bind. The API's port is
 * not checked under --web-only, where an API started elsewhere is expected to hold it.
 */
async function ensurePortsFree() {
  const wanted = DEV_PORTS.filter((p) => (p.key === "api" ? !WEB_ONLY : !API_ONLY));
  const held = [];
  for (const p of wanted) if (!(await isPortFree(PORTS[p.key]))) held.push(p);
  if (held.length === 0) return;
  const taken = DEV_PORTS.map((p) => PORTS[p.key]);
  const lines = [];
  for (const p of held) {
    const port = PORTS[p.key];
    const holder = describePortHolder(port);
    const hint = knownHolderHint(port);
    const free = await nextFreePort(port, { taken });
    if (free) taken.push(free);
    lines.push(
      `  port ${port}, for ${p.label}, is already in use${holder ? ` by ${holder}` : ""}${hint ? ` — ${hint}` : ""}.`,
      free
        ? `    Stop that process, or set ${p.variable}=${free} in the root .env (or the environment).`
        : `    Stop that process, or set ${p.variable} to a free port.`,
    );
  }
  fail([`cannot start: ${held.length === 1 ? "a port is" : "ports are"} taken.`, ...lines].join("\n"));
}

function stopAll(code) {
  stopping ??= stopChildrenAndExit(code);
  return stopping;
}

async function stopChildrenAndExit(code) {
  const processes = processesOrNone();
  const running = (c) => c.exitCode === null && c.signalCode === null;
  // A child that has gone can leave what it ran behind, still in the process group it led.
  const orphans = processes.filter((p) => children.some((c) => !running(c) && p.pgid === c.pid));
  const left = await stopTrees([...children.filter(running), ...orphans].map((p) => p.pid), { processes });
  // A launcher that was forced could not remove its own record.
  const api = children[0];
  if (api && !left.includes(api.pid)) removeApiRecord(REPO_ROOT, PORTS.api, api.pid);
  if (left.length > 0) console.error(`dev: still running: ${left.join(", ")}. Stop it by hand.`);
  process.exit(left.length > 0 ? code || 1 : code);
}

/**
 * Wait until the API answers, and return when the web app may start: it is up, or it took longer than
 * the wait and a warning says so. Anything else ends this run. `api` is the launcher, which lives on
 * while `dotnet watch` rebuilds, restarts the API or waits for a failed build to be fixed.
 */
async function apiAnswers(api) {
  console.log(`dev: waiting for the API at http://localhost:${API_PORT}/health before starting the web app…`);
  const { outcome, reason } = await waitForApi(REPO_ROOT, { app: APP, port: PORTS.api, pid: api.pid, waitSeconds: API_WAIT_SECONDS });
  // Ctrl+C during the wait: whatever came of it, the web app must not start.
  if (stopping) await stopping;
  switch (outcome) {
    case "up":
      console.log("dev: the API is up; starting the web app.");
      return;
    case "timeout":
      console.log(`dev: warning: the API did not come up: ${reason}; starting the web app anyway.`);
      return;
    case "other":
      console.error(`dev: ${reason}. Stopping: stop that process, or set DEV_API_PORT to a free port in the root .env (or the environment).`);
      await stopAll(1);
      return;
    case "exited":
      // start() stops everything on its exit. Windows can show a process gone before that event arrives.
      if (api.exitCode === null && api.signalCode === null) await once(api, "exit");
      await stopAll(api.exitCode ?? 1);
  }
}

/** Start one process, prefixing every line it writes, and stop everything when it exits. */
function start(name, cmd, cmdArgs, { cwd, env = {} }) {
  const child = spawnPortable(cmd, cmdArgs, {
    cwd,
    // A detached child leads its own process group on POSIX, which is what lets killTree reach
    // the server it starts. On Windows taskkill /T does that, and detaching would open a console.
    detached: !IS_WINDOWS,
    stdio: ["ignore", "pipe", "pipe"],
    env: { ...process.env, FORCE_COLOR: "1", ...env },
  });
  const label = `[${name}]`;
  for (const stream of [child.stdout, child.stderr]) prefixLines(stream, label);
  child.on("exit", (code) => {
    if (stopping) return;
    console.log(`dev: ${name} exited with code ${code ?? "?"}; stopping the rest.`);
    stopAll(code ?? 1);
  });
  return child;
}

function prefixLines(stream, label) {
  let buffered = "";
  stream.setEncoding("utf8");
  stream.on("data", (chunk) => {
    const lines = (buffered + chunk).split(/\r?\n/);
    buffered = lines.pop();
    for (const line of lines) process.stdout.write(`${label} ${line}\n`);
  });
  stream.on("end", () => buffered && process.stdout.write(`${label} ${buffered}\n`));
}

/** PostgreSQL and Redis answering, starting them with Docker Compose when they are not. */
function ensureServices() {
  if (SERVICES.every((s) => probe(s.probe))) {
    if (!NO_DOCKER) warnForeignServers();
    return;
  }
  if (NO_DOCKER) fail("PostgreSQL or Redis is not answering, and --no-docker was given. Start them and run again.");
  if (!hasExecutable("docker")) {
    fail("PostgreSQL or Redis is not answering, and docker is not on PATH. Install Docker or start them yourself.");
  }
  // A port that already answers while its container is not running belongs to some other server, and the
  // container will fail to publish on it. With Docker itself down (ps fails) that cannot be told, so nothing is held.
  const running = compose(["ps", "--status", "running", "--services"]);
  const held = running === null ? [] : SERVICES.filter((s) => probe(s.probe) && !running.split(/\r?\n/).includes(s.service));
  console.log("dev: starting PostgreSQL and Redis (docker compose up -d)…");
  const up = runSync("docker", ["compose", "-f", join(REPO_ROOT, "docker-compose.yml"), "up", "-d", "--wait"], {
    cwd: REPO_ROOT,
    stdio: "inherit",
  });
  if (up.status !== 0) {
    if (held.length === 0) fail("docker compose up failed. Is Docker running?");
    fail(
      "docker compose up failed. " +
        held
          .map((s) => `${s.name}'s port is already taken by another server (${probeOutput(s.probe)}): ${portAdvice(s)}.`)
          .join(" "),
    );
  }
  // --wait follows the containers' healthchecks; the probes confirm the ports the API uses.
  for (let i = 0; i < 30; i++) {
    if (SERVICES.every((s) => probe(s.probe))) return;
    sleepSync(1000);
  }
  fail(
    "PostgreSQL or Redis did not start answering within 30 seconds. If .env publishes them on other ports than the " +
      "connection strings name, make the two agree.",
  );
}

/**
 * When a service answers but not from this project's container — a PostgreSQL installed on the
 * machine, another project's container — the API will connect to it, with credentials that were
 * written for the container. Say so rather than leave a login failure to explain it. A Docker that
 * is not running proves nothing either way, so it says nothing.
 */
function warnForeignServers() {
  if (!hasExecutable("docker") || compose(["ps"]) === null) return;
  for (const s of SERVICES) {
    const target = probeOutput(s.probe);
    const configuredPort = target.split(":").pop();
    const published = (compose(["port", s.service, String(s.containerPort)]) ?? "").trim().split(":").pop();
    if (!published) {
      console.log(
        `dev: warning: ${s.name} answers on ${target}, but this project's container is not running — the API will use ` +
          `that other server. If that is intended, run with --no-docker; otherwise ${portAdvice(s)}, then run again.`,
      );
    } else if (published !== configuredPort) {
      console.log(
        `dev: warning: this project's ${s.name} container is published on port ${published}, but the connection string ` +
          `names ${target} — the API will use whatever answers there. Make ${s.portVariable} in .env and the ` +
          "connection strings agree.",
      );
    }
  }
}

function portAdvice(s) {
  return PORT_ADVICE.replace("{variable}", s.portVariable);
}

/** stdout of `docker compose …` on this project's file, or null when it fails (Docker not running, say). */
function compose(composeArgs) {
  const result = runSync("docker", ["compose", "-f", join(REPO_ROOT, "docker-compose.yml"), ...composeArgs], {
    cwd: REPO_ROOT,
    encoding: "utf8",
    stdio: ["ignore", "pipe", "ignore"],
  });
  return result.status === 0 ? String(result.stdout ?? "") : null;
}

function probe(script) {
  return runSync("node", [join(REPO_ROOT, "scripts", script)], { cwd: REPO_ROOT, stdio: "ignore" }).status === 0;
}

/** The `host:port` a probe names when its service answers ("ready host:port"), or "" when it does not. */
function probeOutput(script) {
  const result = runSync("node", [join(REPO_ROOT, "scripts", script)], {
    cwd: REPO_ROOT,
    encoding: "utf8",
    stdio: ["ignore", "pipe", "ignore"],
  });
  return String(result.stdout ?? "").trim().replace(/^ready\s+/, "");
}

function fail(message) {
  console.error(`dev: ${message}`);
  process.exit(1);
}
