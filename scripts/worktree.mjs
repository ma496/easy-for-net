#!/usr/bin/env node
/**
 * Make a git worktree independent of every other checkout, and remove what it leaves behind.
 *
 *   pnpm worktree:setup [--no-install]   # in the worktree, once; safe to run again
 *   pnpm worktree:clean [--list]         # anywhere: drop the databases of worktrees that are gone
 *
 * `setup` copies the git-ignored settings a new worktree lacks from the main checkout, giving this
 * worktree its own development and test databases, Redis key prefix and ports. The API and the tests
 * create the databases themselves. Settings already in the worktree are kept, with only those values
 * corrected. Secret values are copied from file to file and never printed.
 *
 * What each worktree was given is recorded in the git directory all checkouts share
 * (`<git dir>/worktree-setup/<id>.json`, no credentials), so two worktrees never get the same ports and
 * `clean` still knows a worktree's databases once it is deleted. The id is also written in the
 * worktree's own git directory, which goes with the worktree: a record whose id is nowhere is a
 * worktree that is gone.
 */
import { existsSync, mkdirSync, readFileSync, readdirSync, realpathSync, rmSync, writeFileSync } from "node:fs";
import { basename, join, resolve } from "node:path";
import { linkSkills } from "./link-skills.mjs";
import { readDotenvValues } from "./lib/deploy-vps.mjs";
import { isBlockedPort, isPortFree, readDevPorts } from "./lib/dev-ports.mjs";
import { hasExecutable, isAlive, runSync, scriptArgs, sleepSync } from "./lib/proc.mjs";
import { APPS, REPO_ROOT } from "./lib/project-config.mjs";
import {
  composeProjectName,
  connectionParts,
  databaseNames,
  databasesToDrop,
  isolateSettings,
  isWorktreeId,
  pickPortBlock,
  upsertDotenv,
  worktreeId,
} from "./lib/worktree-setup.mjs";

const args = scriptArgs();
const command = args.find((a) => !a.startsWith("--"));
const say = (message) => console.log(`worktree: ${message}`);
const LOCK_WAIT_SECONDS = 60;
const MARKER = "worktree-setup-id";
/** The main checkout's `.env` values a worktree needs: how to reach the shared containers, and no secret of production's. */
const SHARED_ENV = ["DEV_POSTGRES_PORT", "DEV_REDIS_PORT", "DEV_POSTGRES_USER", "DEV_POSTGRES_PASSWORD", "DEV_REDIS_PASSWORD"];

const USAGE = "usage: pnpm worktree:setup [--no-install] | pnpm worktree:clean [--list]";
const known = { setup: ["--no-install"], clean: ["--list"] }[command];
if (args.includes("--help") || !known || args.some((a) => a.startsWith("--") && !known.includes(a))) {
  console.log(USAGE);
  process.exit(args.includes("--help") ? 0 : 2);
}

const GIT_DIR = realpathSync(git("rev-parse", "--absolute-git-dir"));
const COMMON_DIR = realpathSync(resolve(REPO_ROOT, git("rev-parse", "--git-common-dir")));
const RECORDS = join(COMMON_DIR, "worktree-setup");
// The first entry git lists is always the main checkout.
const MAIN = git("worktree", "list", "--porcelain").split(/\r?\n/)[0].replace(/^worktree /, "");

try {
  if (command === "setup") await setup();
  else clean();
} catch (err) {
  fail(err.message);
}

async function setup() {
  if (GIT_DIR === COMMON_DIR) fail("this is the main checkout. Run it in a worktree (git worktree add <path> -b <branch>).");
  const mainPorts = readDevPorts({ env: {}, root: MAIN, allowBlocked: true });
  const sources = APPS.map((app) => ({
    app,
    defaults: readJson(join(REPO_ROOT, app.backend, "Source", "appsettings.json")),
    development: readSettings(app, "Development"),
    testing: readSettings(app, "Testing"),
  }));

  const record = await withLock(async () => {
    const others = readRecords();
    const marker = join(GIT_DIR, MARKER);
    const mine = existsSync(marker) ? others.find((r) => r.id === readFileSync(marker, "utf8").trim()) : undefined;
    const live = liveIds();
    const reserved = others.filter((r) => r !== mine && live.has(r.id)).map((r) => r.ports);
    const id = mine?.id ?? worktreeId(basename(REPO_ROOT));
    const kept = mine && ownPorts(mine.ports);
    const blocked = Object.values(kept ?? {}).filter(isBlockedPort);
    if (blocked.length > 0) say(`browsers and Node's fetch refuse port ${blocked.join(" and ")}: giving this worktree other ports.`);
    const own = {
      id,
      path: REPO_ROOT,
      // A second run keeps the ports, including any the developer has moved since, unless one is unusable.
      ports: kept && blocked.length === 0 ? kept : await pickPortBlock(mainPorts, reserved, isPortFree),
      databases: mine?.databases ?? databaseNames(sources.map((s) => mainDatabase(s)), id),
    };
    if (own.databases.length !== APPS.length) throw new Error("the apps in agentic.config.json changed since this worktree was set up; make a new worktree.");
    mkdirSync(RECORDS, { recursive: true });
    writeFileSync(join(RECORDS, `${id}.json`), `${JSON.stringify(own, null, 2)}\n`);
    writeFileSync(marker, `${id}\n`);
    return own;
  });

  sources.forEach((source, i) => {
    const { app, defaults } = source;
    const prefix = `${readMain(app, "Development")?.Redis?.InstanceName ?? defaults.Redis?.InstanceName ?? ""}${record.id}:`;
    const names = record.databases[i];
    writeSecret(settingsPath(REPO_ROOT, app, "Development"), isolateSettings(source.development, defaults, { database: names.development, redisPrefix: prefix }));
    writeSecret(settingsPath(REPO_ROOT, app, "Testing"), isolateSettings(source.testing, defaults, { database: names.testing, redisPrefix: `${prefix}test:` }));
    say(`${app.name}: databases ${names.development} and ${names.testing}`);
  });
  writeEnv(record.ports);
  say(`ports: proxy ${record.ports.proxy}, web ${record.ports.web}, API ${record.ports.api}`);

  linkSkills(REPO_ROOT);
  if (!args.includes("--no-install")) {
    for (const app of APPS) {
      say(`installing ${app.web}…`);
      const res = runSync("pnpm", ["install", "--frozen-lockfile", "--prefer-offline"], { cwd: join(REPO_ROOT, app.web), stdio: "inherit" });
      if (res.status !== 0) throw new Error(`pnpm install failed in ${app.web}. The settings are written; fix it and run this again.`);
    }
  }
  say(`ready: pnpm dev serves ${(APPS[0].devHosts ?? ["localhost"]).map((h) => `http://${h}:${record.ports.proxy}`).join(" and ")}`);
  say("after the worktree is removed, `pnpm worktree:clean` in any other checkout drops its databases.");
}

/** Drop the databases of every recorded worktree that is gone, then its record. */
function clean() {
  const live = liveIds();
  const gone = readRecords().filter((r) => !live.has(r.id));
  if (gone.length === 0) return say("nothing to clean: every worktree that was set up still exists.");
  let failed = false;
  for (const record of gone) {
    say(`${record.path} is gone`);
    try {
      for (const server of servers()) {
        const names = databasesToDrop(record, sql(server, "SELECT datname FROM pg_database;"));
        for (const name of names) {
          if (!args.includes("--list")) sql(server, `DROP DATABASE IF EXISTS "${name}" WITH (FORCE);`);
          say(`  ${args.includes("--list") ? "would drop" : "dropped"} ${name}`);
        }
      }
      if (!args.includes("--list")) rmSync(join(RECORDS, `${record.id}.json`), { force: true });
    } catch (err) {
      // The record stays, so the next run tries again.
      failed = true;
      console.error(`worktree:   ${err.message}`);
    }
  }
  if (failed) process.exitCode = 1;
}

/** Each distinct PostgreSQL server the main checkout's settings name. */
function servers() {
  const found = new Map();
  for (const app of APPS) {
    const defaults = readJson(join(REPO_ROOT, app.backend, "Source", "appsettings.json"));
    for (const environment of ["Development", "Testing"]) {
      const cs = readMain(app, environment)?.ConnectionStrings?.DefaultConnection ?? defaults.ConnectionStrings?.DefaultConnection;
      if (!cs) continue;
      const server = connectionParts(cs);
      found.set(`${server.host}:${server.port}`, server);
    }
  }
  return [...found.values()];
}

/**
 * Run one statement and return its lines: with `psql` where it is installed, else with the one inside the
 * container that publishes the port. The password goes in the environment, never argv.
 */
function sql(server, statement) {
  const flags = ["-X", "-A", "-t", "-q", "-v", "ON_ERROR_STOP=1", "-U", server.user, "-d", "postgres"];
  const options = { encoding: "utf8", input: statement, env: { ...process.env, PGPASSWORD: server.password } };
  const where = `${server.host}:${server.port}`;
  let result;
  if (hasExecutable("psql")) result = runSync("psql", ["-h", server.host, "-p", String(server.port), ...flags], options);
  else {
    if (!["localhost", "127.0.0.1", "::1"].includes(server.host.toLowerCase())) throw new Error(`install psql to reach PostgreSQL at ${where}.`);
    const ps = runSync("docker", ["ps", "--quiet", "--filter", `publish=${server.port}`], { encoding: "utf8" });
    const container = ps.status === 0 ? ps.stdout.trim().split(/\s+/)[0] : "";
    if (!container) throw new Error(`no container publishes PostgreSQL's port ${server.port}. Start it (docker compose up -d) and run this again.`);
    result = runSync("docker", ["exec", "-i", "-e", "PGPASSWORD", container, "psql", ...flags], options);
  }
  if (result.status !== 0) throw new Error(`PostgreSQL at ${where} refused: ${String(result.stderr ?? result.error?.message ?? "").trim()}`);
  return result.stdout.split(/\r?\n/).filter(Boolean);
}

/**
 * The ids of the worktrees that still exist. A locked one counts even while its folder cannot be seen:
 * `git worktree lock` is how a worktree on a drive that is not mounted is kept.
 */
function liveIds() {
  const ids = new Set();
  const admin = join(COMMON_DIR, "worktrees");
  for (const name of existsSync(admin) ? readdirSync(admin) : []) {
    const dir = join(admin, name);
    const marker = join(dir, MARKER);
    if (!existsSync(marker)) continue;
    const link = existsSync(join(dir, "gitdir")) ? resolve(dir, readFileSync(join(dir, "gitdir"), "utf8").trim()) : "";
    if (existsSync(join(dir, "locked")) || (link && existsSync(link))) ids.add(readFileSync(marker, "utf8").trim());
  }
  return ids;
}

function readRecords() {
  if (!existsSync(RECORDS)) return [];
  return readdirSync(RECORDS)
    .filter((f) => f.endsWith(".json"))
    .map((f) => readJson(join(RECORDS, f)))
    .filter((r) => isWorktreeId(r.id));
}

/** One setup at a time, or two worktrees set up together would be given the same ports. */
async function withLock(action) {
  const path = join(COMMON_DIR, "worktree-setup.lock");
  const deadline = Date.now() + LOCK_WAIT_SECONDS * 1000;
  for (;;) {
    try {
      writeFileSync(path, String(process.pid), { flag: "wx" });
      break;
    } catch (err) {
      if (err.code !== "EEXIST") throw err;
    }
    if (Date.now() > deadline) {
      const holder = existsSync(path) ? Number(readFileSync(path, "utf8")) : 0;
      throw new Error(
        holder && isAlive(holder) ? `another worktree setup (pid ${holder}) is still running.` : `an earlier setup was interrupted: delete ${path} and run this again.`,
      );
    }
    sleepSync(200);
  }
  try {
    return await action();
  } finally {
    rmSync(path, { force: true });
  }
}

/** The ports this worktree's `.env` names, or the recorded ones when it no longer says. */
function ownPorts(recorded) {
  const { proxy, web, api, sources } = readDevPorts({ env: {}, root: REPO_ROOT, allowBlocked: true });
  const now = { proxy, web, api };
  return Object.fromEntries(Object.keys(now).map((k) => [k, sources[k] === ".env" ? now[k] : recorded[k]]));
}

function writeEnv(ports) {
  const path = join(REPO_ROOT, ".env");
  const main = join(MAIN, ".env");
  const shared = existsSync(main) ? readDotenvValues(readFileSync(main, "utf8"), [...SHARED_ENV, "COMPOSE_PROJECT_NAME"]) : {};
  const text = existsSync(path)
    ? readFileSync(path, "utf8")
    : "# Written by `pnpm worktree:setup`: this worktree's ports, and how to reach the main checkout's containers.\n";
  // Compose reads $ and # inside a value; single quotes keep a password as it is.
  const quoted = Object.fromEntries(Object.entries(shared).map(([k, v]) => [k, /^[\w.:-]*$/.test(v) ? v : `'${v}'`]));
  writeFileSync(
    path,
    upsertDotenv(text, {
      ...quoted,
      COMPOSE_PROJECT_NAME: shared.COMPOSE_PROJECT_NAME || composeProjectName(basename(MAIN)),
      DEV_PROXY_PORT: ports.proxy,
      DEV_WEB_PORT: ports.web,
      DEV_API_PORT: ports.api,
    }),
    { mode: 0o600 },
  );
}

function settingsPath(root, app, environment) {
  return join(root, app.backend, "Source", `appsettings.${environment}.json`);
}

function readMain(app, environment) {
  const path = settingsPath(MAIN, app, environment);
  return existsSync(path) ? readJson(path) : undefined;
}

/** This worktree's own settings when it has some, else the main checkout's. */
function readSettings(app, environment) {
  const own = settingsPath(REPO_ROOT, app, environment);
  const settings = existsSync(own) ? readJson(own) : readMain(app, environment);
  if (!settings) throw new Error(`the main checkout has no ${settingsPath(MAIN, app, environment)} to copy.`);
  return settings;
}

function mainDatabase({ app, defaults }) {
  const cs = readMain(app, "Development")?.ConnectionStrings?.DefaultConnection ?? defaults.ConnectionStrings?.DefaultConnection;
  return cs ? connectionParts(cs).database : app.name;
}

function writeSecret(path, settings) {
  writeFileSync(path, `${JSON.stringify(settings, null, 2)}\n`, { mode: 0o600 });
}

/** Node's own parse error quotes the text around the fault, which in a settings file may be a secret. */
function readJson(path) {
  const text = readFileSync(path, "utf8").replace(/^\uFEFF/, "");
  try {
    return JSON.parse(text);
  } catch {
    throw new Error(`${path} is not valid JSON.`);
  }
}

function git(...gitArgs) {
  const res = runSync("git", gitArgs, { cwd: REPO_ROOT, encoding: "utf8" });
  if (res.status !== 0) fail(`git ${gitArgs.join(" ")} failed: ${String(res.stderr ?? "").trim()}`);
  return res.stdout.trim();
}

function fail(message) {
  console.error(`worktree: ${message}`);
  process.exit(1);
}
