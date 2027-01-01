#!/usr/bin/env node
/**
 * This checkout's local API of one app: find or start it, and stop it (lib/local-api.mjs).
 *
 *   node scripts/local-api.mjs up --app <name> --port 5000                 # adopt it, or start it
 *   node scripts/local-api.mjs up --app <name> --port 5000 --adopt-only    # start and stop nothing
 *   node scripts/local-api.mjs up --app <name> --url http://localhost:5000 # only the one there; starts nothing
 *   node scripts/local-api.mjs down --app <name> --port 5000               # stop the one recorded there
 *
 * `up` exits 0 only when the API is proven to be this checkout's, this app's and on the current
 * source, and prints one JSON line on stdout: `{ "url", "port", "started" }`, `started` saying
 * whether this call started it and the caller should stop it. The port is not always the one asked
 * for. Everything else goes to stderr. Both commands exit 1 when they fail, and the last line on
 * stderr is then the reason.
 *
 * Without `--app` it is EFN_APP's, else the first of `apps`; without `--port`, DEV_API_PORT (the
 * environment, then the root .env), then 5000. LOCAL_API_WAIT_SECONDS (300) is how long a started API
 * may take to answer, LOCAL_API_STOP_SECONDS (30) how long a stopped one may take to go.
 */
import { devApiPort, refuseBlockedPort } from "./lib/dev-ports.mjs";
import { STOP_SECONDS, WAIT_SECONDS, findOrStartApi, stopApi } from "./lib/local-api.mjs";
import { scriptArgs } from "./lib/proc.mjs";
import { REPO_ROOT, appArg, positiveInt, selectApp } from "./lib/project-config.mjs";

const args = scriptArgs();
const say = (message) => console.error(`local-api: ${message}`);
const valueOf = (name) => (args.includes(name) ? (args[args.indexOf(name) + 1] ?? "") : undefined);

const commands = { up, down };
const command = commands[args[0]];
if (!command) {
  console.error("usage: node scripts/local-api.mjs up|down [--app <name>] [--port <port>] [--adopt-only] [--url <url>]");
  process.exit(1);
}
try {
  await command(selectApp(appArg(args)));
} catch (err) {
  fail(err.message);
}

async function up(app) {
  const url = valueOf("--url")?.replace(/\/+$/, "");
  if (url !== undefined && !/^https?:$/.test(URL.parse(url)?.protocol)) fail(`--url ${JSON.stringify(url)} is not a URL of a local API.`);
  const waitSeconds = positiveInt(process.env.LOCAL_API_WAIT_SECONDS, WAIT_SECONDS, "LOCAL_API_WAIT_SECONDS");
  const options = url === undefined ? { port: wantedPort(), adoptOnly: args.includes("--adopt-only") } : { url };
  if (url === undefined) refuseBlockedPort(options.port, `--port ${options.port}`);
  else if (URL.parse(url).port) refuseBlockedPort(Number(URL.parse(url).port), `the port of --url ${url}`);
  const result = await findOrStartApi(REPO_ROOT, { app, ...options, waitSeconds, log: say });
  if (!result.ok) fail(result.reason);
  console.log(JSON.stringify({ url: result.url, port: result.port, started: result.started }));
}

async function down(app) {
  const waitSeconds = positiveInt(process.env.LOCAL_API_STOP_SECONDS, STOP_SECONDS, "LOCAL_API_STOP_SECONDS");
  const { ok, message } = await stopApi(REPO_ROOT, { app, port: wantedPort(), waitSeconds });
  if (!ok) fail(message);
  say(message);
}

function wantedPort() {
  const raw = valueOf("--port");
  const port = raw === undefined ? devApiPort({ root: REPO_ROOT }) : Number(raw);
  if (!Number.isInteger(port) || port < 1 || port > 65535) fail(`--port ${JSON.stringify(raw)} is not a port number.`);
  return port;
}

function fail(reason) {
  say(reason);
  process.exit(1);
}
