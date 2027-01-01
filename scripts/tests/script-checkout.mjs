/**
 * A throwaway git checkout that runs the real scripts against a stub API.
 *
 * It holds a copy of `scripts/`, apps of its own and a config whose service commands are the ones the
 * repository ships, so a test runs `verify.mjs` and its neighbours as a caller does. Only the API
 * launcher is replaced: the stub picks its app, records itself and answers `/health` as the real one
 * does, with no build. Nothing here depends on the host project's paths.
 */
import { spawn, spawnSync } from "node:child_process";
import { cpSync, existsSync, mkdirSync, mkdtempSync, readFileSync, realpathSync, rmSync, writeFileSync } from "node:fs";
import net from "node:net";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { setTimeout as sleep } from "node:timers/promises";
import { isAlive } from "../lib/proc.mjs";
import { REPO_ROOT, config } from "../lib/project-config.mjs";

/** Every stub that started, one JSON line each: what the clean-up stops and `running()` reads. */
const STUB_LOG = ".agent-runs/stubs.jsonl";

/** `/health` also names the app, which the real API does not do, so a check can say which one it reached. */
const STUB_LAUNCHER = `
import { appendFileSync, mkdirSync } from "node:fs";
import { createServer } from "node:http";
import { backendFingerprint, removeApiRecord, writeApiRecord } from "./lib/api-freshness.mjs";
import { scriptArgs } from "./lib/proc.mjs";
import { REPO_ROOT, appArg, selectApp } from "./lib/project-config.mjs";

const app = selectApp(appArg(scriptArgs()));
const port = Number(process.env.PORT);
mkdirSync(".agent-runs", { recursive: true });
appendFileSync(${JSON.stringify(STUB_LOG)}, JSON.stringify({ app: app.name, port, pid: process.pid }) + "\\n");
writeApiRecord(REPO_ROOT, {
  pid: process.pid, port, app: app.name, repoRoot: REPO_ROOT, watch: false,
  fingerprint: backendFingerprint(REPO_ROOT, app), startedAt: new Date().toISOString(),
});
process.on("exit", () => removeApiRecord(REPO_ROOT, port, process.pid));
for (const sig of ["SIGINT", "SIGTERM"]) process.on(sig, () => process.exit(0));
createServer((_, res) => {
  res.setHeader("content-type", "application/json");
  res.end(JSON.stringify({ status: "ok", repoRoot: REPO_ROOT, app: app.name }));
}).listen(port, "localhost");
// Never outlives a test run that was itself killed.
setTimeout(() => process.exit(1), 120_000);
`;

/** The live check: says which app answered, and fails while \`fail-<app>\` exists. */
const LIVE_CHECK = `
import { existsSync } from "node:fs";
const { app } = await (await fetch(process.argv[2] + "/health")).json();
console.log("live check reached " + app);
process.exit(existsSync("fail-" + app) ? 1 : 0);
`;

/** A dependency that is always up, and says whose settings it was asked with. */
const PROBE = `
import { appendFileSync } from "node:fs";
import { selectApp } from "./scripts/lib/project-config.mjs";
appendFileSync(".agent-runs/probes.log", selectApp().name + "\\n");
console.log("ready");
`;

/** A port nothing holds right now. */
export function freePort() {
  return new Promise((resolve, reject) => {
    const server = net.createServer();
    server.once("error", reject);
    server.listen(0, "127.0.0.1", () => {
      const { port } = server.address();
      server.close(() => resolve(port));
    });
  });
}

/** An `apps` entry of the checkout. */
export const appEntry = (name) => ({ name, backend: `apps/${name}/backend`, web: `apps/${name}/web` });

/** A source file of an app's API. */
export const sourceOf = (app) => `${appEntry(app).backend}/Source/Program.cs`;

/** The environment of the developer or agent running the suite must not choose the app, port or config. */
function cleanEnv() {
  const own = /^(GIT_|GATE_|DEV_|AGENTIC_CONFIG$|EFN_APP$|PORT$|SERVICE_PREBUILT$|NODE_TEST_CONTEXT$)/;
  return Object.fromEntries(Object.entries(process.env).filter(([key]) => !own.test(key)));
}

/**
 * Make a checkout, committed on `main`, and remove it with everything it started when the test ends.
 *
 * @param {import("node:test").TestContext} t
 * @param {{ apps?: string[], checks?: object[] }} [options] `checks` replaces the one live check
 */
export async function scriptCheckout(t, { apps = ["alpha", "beta"], checks } = {}) {
  const root = realpathSync(mkdtempSync(join(tmpdir(), "efn-scripts-")));
  const env = cleanEnv();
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
  const running = () => started().filter((s) => isAlive(s.pid));

  const children = new Set();
  /** Run a command from the checkout to its end. */
  const run = (...args) =>
    new Promise((resolve, reject) => {
      const child = spawn(process.execPath, args, { cwd: root, env });
      children.add(child);
      let output = "";
      for (const stream of [child.stdout, child.stderr]) stream.on("data", (d) => (output += d));
      child.once("error", reject);
      child.once("close", (code) => {
        children.delete(child);
        resolve({ code, output });
      });
    });

  t.after(async () => {
    for (const child of children) child.kill("SIGKILL");
    for (const { pid } of running()) process.kill(pid, "SIGKILL");
    for (let i = 0; i < 50 && running().length > 0; i++) await sleep(100);
    rmSync(root, { recursive: true, force: true, maxRetries: 10, retryDelay: 100 });
  });

  cpSync(join(REPO_ROOT, "scripts"), join(root, "scripts"), { recursive: true, filter: (from) => from !== join(REPO_ROOT, "scripts", "tests") });
  write("scripts/serve-api.mjs", STUB_LAUNCHER);
  write("live-check.mjs", LIVE_CHECK);
  write("probe.mjs", PROBE);
  write(".gitignore", ".agent-runs/\n");
  write("package.json", "{}\n");
  for (const app of apps) write(sourceOf(app), "// first\n");
  write(
    "agentic.config.json",
    JSON.stringify({
      apps: apps.map(appEntry),
      verify: {
        gate: "node --version",
        checks: checks ?? [{ name: "live", when: ["/backend/Source/", "^shared/"], run: "node live-check.mjs {{api}}", needsService: true }],
        service: {
          ...config.verify.service,
          startTimeoutSeconds: 20,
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
    started,
    running,
    /** Change an app's API source, so a diff reaches it and an API started earlier is stale. */
    edit: (app) => write(sourceOf(app), `// edited ${process.hrtime.bigint()}\n`),
    verify: (...args) => run("scripts/verify.mjs", "--port", String(port), ...args),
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
