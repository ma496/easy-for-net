import { strict as assert } from "node:assert";
import { existsSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, test } from "node:test";
import { IS_WINDOWS } from "../lib/proc.mjs";
import { appEntry, freePort, isRunning, scriptCheckout, sourceOf } from "./script-checkout.mjs";

const separateDir = (c, app) => join(c.root, `.agent-runs/api-bin/${app}`);
const ownBin = (c, app) => join(c.root, `${appEntry(app).backend}/Source/bin/Debug`);
const sourceNow = (c, app) => readFileSync(join(c.root, sourceOf(app)), "utf8");

/** What the API on `port` says of itself: its `source`, the file it runs `from` and what it was given. */
const api = async (port) => (await fetch(`http://localhost:${port}/health`)).json();

/** An API of `app` a developer started, which holds the app's build output. Returns its port and the launcher's pid. */
async function developersApi(c, app, port) {
  port ??= await freePort();
  const pid = await c.spawnNode([join(c.root, "scripts/serve-api.mjs"), "--app", app], { extraEnv: { PORT: String(port) } });
  assert.equal((await api(port)).from, join(ownBin(c, app), "Backend.dll"));
  return { port, pid };
}

const up = async (c, app, ...args) => {
  const result = await c.localApi("up", app, args);
  assert.equal(result.code, 0, result.output);
  return JSON.parse(result.stdout);
};

// The stub `dotnet` is a script with no extension, which Windows does not start.
describe("an API whose build output is held", { concurrency: 4, skip: IS_WINDOWS }, () => {
  test("is built into the app's separate folder and run from there, on the current source, and stopped", async (t) => {
    const c = await scriptCheckout(t, { launcher: true });
    const dev = await developersApi(c, "beta");
    const before = sourceNow(c, "beta");
    c.edit("beta");
    const own = await up(c, "beta");
    const said = await api(own.port);
    assert.equal(said.from, join(separateDir(c, "beta"), "Backend.dll"));
    assert.equal(said.source, sourceNow(c, "beta"));
    assert.equal(said.cwd, join(c.root, appEntry("beta").backend, "Source"));
    assert.equal((await up(c, "beta")).started, false);

    const down = await c.localApi("down", "beta");
    assert.equal(down.code, 0, down.output);
    assert.match(down.output, /stopped api/);
    assert.deepEqual(c.running().map((s) => s.port), [dev.port]);
    assert.equal((await api(dev.port)).source, before);
  });

  test("keeps to its own build output when only another app's is held", async (t) => {
    const c = await scriptCheckout(t, { launcher: true });
    await developersApi(c, "alpha");
    const own = await up(c, "beta");
    assert.equal((await api(own.port)).from, join(ownBin(c, "beta"), "Backend.dll"));
  });

  test("is built into a folder of each app's own", async (t) => {
    const c = await scriptCheckout(t, { launcher: true });
    await Promise.all([developersApi(c, "alpha"), developersApi(c, "beta")]);
    for (const app of ["alpha", "beta"]) {
      const own = await up(c, app, "--port", String(await freePort()));
      assert.equal((await api(own.port)).from, join(separateDir(c, app), "Backend.dll"));
    }
    assert.equal(c.running().length, 4);
  });

  test("is refused, with nothing overwritten, when its separate folder is held too", async (t) => {
    const c = await scriptCheckout(t, { launcher: true });
    await developersApi(c, "beta");
    const first = await up(c, "beta");
    const source = sourceNow(c, "beta");
    c.edit("beta");
    const second = await c.localApi("up", "beta", ["--port", String(await freePort())]);
    assert.equal(second.code, 1, second.output);
    assert.match(second.stderr.trim().split("\n").at(-1), /build output.*pid \d+/);
    assert.equal((await api(first.port)).source, source);
    assert.match(readFileSync(join(separateDir(c, "beta"), "Backend.dll"), "utf8"), /\/\/ first/);
    assert.equal(c.running().length, 2);
  });

  test("fails with the compiler's words when it does not build, and leaves nothing running", async (t) => {
    const c = await scriptCheckout(t, { launcher: true });
    const dev = await developersApi(c, "beta");
    c.write("build-fails", "");
    const result = await c.localApi("up", "beta");
    assert.equal(result.code, 1, result.output);
    assert.match(result.stderr, /error CS1002/);
    assert.deepEqual(c.running().map((s) => s.port), [dev.port]);
  });

  test("is checked by verify from the separate folder, though its gate has just built", async (t) => {
    const c = await scriptCheckout(t, { launcher: true });
    const dev = await developersApi(c, "beta");
    c.edit("beta");
    c.write("gate-steps", JSON.stringify(["dotnet build"]));
    const { code, output } = await c.verify("--autostart", "--keep-stack");
    assert.equal(code, 0, output);
    assert.match(output, /live check reached beta/);
    const own = c.running().find((s) => s.app === "beta" && s.port !== dev.port);
    const said = await api(own.port);
    assert.equal(said.from, join(separateDir(c, "beta"), "Backend.dll"));
    assert.equal(said.source, sourceNow(c, "beta"));
    assert.equal(isRunning(dev.pid), true);
  });
});

describe("stack up beside a developer's API", { concurrency: 2, skip: IS_WINDOWS }, () => {
  test("starts its own from the separate folder with the proxy's origins, and down leaves the developer's", async (t) => {
    const c = await scriptCheckout(t, { launcher: true });
    c.addNext(appEntry("beta").web);
    c.write(`${appEntry("beta").backend}/Source/appsettings.json`, JSON.stringify({ Web: { DefaultDomain: "http://localhost:3000" } }));
    const dev = await developersApi(c, "beta");
    // The stack looks for its API's port from the developer's own.
    const env = { DEV_API_PORT: String(dev.port) };
    const result = await c.stack(["up", "--app", "beta"], env);
    assert.equal(result.code, 0, result.output);
    const { ports, pids, logs } = c.stackRecord();
    assert.notEqual(ports.api, dev.port);
    const said = await api(ports.api);
    assert.equal(said.from, join(separateDir(c, "beta"), "Backend.dll"));
    assert.equal(said.domain, `http://localhost:${ports.proxy}`);
    assert.match(readFileSync(logs.api, "utf8"), /listening/);

    const again = await c.stack(["up", "--app", "beta"], env);
    assert.match(again.output, /reusing it/);
    assert.deepEqual(c.stackRecord().pids, pids);

    const down = await c.stack(["down"], env);
    assert.equal(down.code, 0, down.output);
    assert.match(down.output, new RegExp(`stopped api \\(pid ${pids.api}\\)`));
    assert.deepEqual(c.running().map((s) => s.port), [dev.port]);
  });

  test("writes its failure down and leaves nothing of its own when its API cannot be built or started", async (t) => {
    const c = await scriptCheckout(t, { launcher: true });
    const dev = await developersApi(c, "beta");
    const failure = () => JSON.parse(readFileSync(join(c.root, ".agent-runs/stack-failure.json"), "utf8")).reason;
    c.write("build-fails", "");
    const unbuilt = await c.stack(["up", "--app", "beta"]);
    assert.equal(unbuilt.code, 1, unbuilt.output);
    assert.match(unbuilt.output, /error CS1002/);
    assert.match(failure(), /the API did not come up/);

    c.write(".agent-runs/api-bin/beta/Other.dll", "console.log('up'); setInterval(() => {}, 1000);");
    const other = await c.spawnNode([join(separateDir(c, "beta"), "Other.dll")]);
    const held = await c.stack(["up", "--app", "beta"]);
    assert.equal(held.code, 1, held.output);
    assert.match(failure(), new RegExp(`build output.*pid ${other}`));
    assert.equal(c.stackRecord(), null);
    assert.equal(existsSync(join(c.root, ".agent-runs/stack.lock")), false);
    assert.deepEqual([dev.pid, other].map(isRunning), [true, true]);
    assert.equal(c.running().length, 1);
  });
});
