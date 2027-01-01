import { strict as assert } from "node:assert";
import { existsSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, test } from "node:test";
import { setTimeout as sleep } from "node:timers/promises";
import { IS_WINDOWS } from "../lib/proc.mjs";
import { isRunning, scriptCheckout, sourceOf } from "./script-checkout.mjs";

const WEB_STARTED = /\[web\] listening/;
const hostOf = (c) => Number(readFileSync(join(c.root, "watch.pid"), "utf8"));
const apiRecord = (c) => join(c.root, `.agent-runs/api-${c.port}.json`);

/** Start an app's API under `dotnet watch`, as `pnpm dev` does; the pids of the launcher, the host and the API. */
async function startWatched(c, app) {
  const launcher = await c.spawnNode([join(c.root, "scripts/serve-api.mjs"), "--app", app, "--watch"], { extraEnv: { PORT: String(c.port) } });
  return [launcher, hostOf(c), c.running()[0].pid];
}

// The stub `dotnet watch` ignores SIGTERM, as the real one does on Linux. It is a script with no
// extension, which Windows does not start; there, being told to stop ends a process anyway.
describe("a dotnet watch that ignores being told to stop", { concurrency: 4, skip: IS_WINDOWS }, () => {
  test("is ended by Ctrl+C on pnpm dev, which leaves nothing running", async (t) => {
    const c = await scriptCheckout(t, { launcher: true });
    const dev = c.dev("alpha");
    await dev.until(WEB_STARTED);
    const host = hostOf(c);
    dev.interrupt();
    assert.equal(await dev.ended, 0, dev.output());
    assert.equal(isRunning(host), false);
    assert.deepEqual(await dev.left(), []);
    assert.equal(existsSync(apiRecord(c)), false);
  });

  test("is ended when Ctrl+C comes while pnpm dev waits for its API, and no web app is started", async (t) => {
    const c = await scriptCheckout(t, { launcher: true });
    c.write("no-answer", "");
    const dev = c.dev("alpha");
    await dev.until(/^(?=[\s\S]*\[api\] starting)(?=[\s\S]*\[proxy\] dev-proxy)/);
    dev.interrupt();
    assert.equal(await dev.ended, 0, dev.output());
    assert.doesNotMatch(dev.output(), WEB_STARTED);
    assert.deepEqual(await dev.left(), []);
  });

  test("is ended with its API before an edit that needs a restart is served", async (t) => {
    const c = await scriptCheckout(t, { launcher: true });
    const [launcher, host, api] = await startWatched(c, "beta");
    c.edit("beta");
    const edited = readFileSync(join(c.root, sourceOf("beta")), "utf8");
    await fetch(`http://localhost:${c.port}/needs-restart`);
    let source;
    for (let i = 0; i < 150 && source !== edited; i++) {
      await sleep(100);
      source = await fetch(`http://localhost:${c.port}/health`).then(async (r) => (await r.json()).source, () => null);
    }
    assert.equal(source, edited);
    assert.deepEqual([launcher, host, api].map(isRunning), [true, false, false]);
    assert.equal(c.running().length, 1);
  });

  test("is not started again when the launcher is told to stop during a restart", async (t) => {
    const c = await scriptCheckout(t, { launcher: true });
    const [launcher, host, api] = await startWatched(c, "beta");
    await fetch(`http://localhost:${c.port}/needs-restart`);
    await sleep(1000);
    process.kill(launcher, "SIGTERM");
    for (let i = 0; i < 150 && isRunning(launcher); i++) await sleep(100);
    assert.deepEqual([launcher, host, api].map(isRunning), [false, false, false]);
    assert.deepEqual(c.running(), []);
  });

  for (const command of ["stop-app", "stop-api"]) {
    test(`is ended by ${command}`, async (t) => {
      const c = await scriptCheckout(t, { launcher: true });
      const pids = await startWatched(c, "beta");
      const { code, output } = await c.run(`scripts/${command}.mjs`);
      assert.equal(code, 0, output);
      assert.match(output, new RegExp(`${command}: stopped \\d process`));
      // The launcher ends by itself once its host has gone.
      for (let i = 0; i < 50 && pids.some(isRunning); i++) await sleep(100);
      assert.deepEqual(pids.map(isRunning), [false, false, false]);
    });
  }

  test("is ended with the whole of pnpm dev by stop-app", async (t) => {
    const c = await scriptCheckout(t, { launcher: true });
    const dev = c.dev("alpha");
    await dev.until(WEB_STARTED);
    const { code, output } = await c.run("scripts/stop-app.mjs");
    assert.equal(code, 0, output);
    // It was left to stop by itself, not forced.
    assert.equal(await dev.ended, 0, dev.output());
    assert.deepEqual(await dev.left(), []);
    assert.equal(existsSync(apiRecord(c)), false);
  });

  test("is ended by pnpm dev when the launcher above it is killed outright", async (t) => {
    const c = await scriptCheckout(t, { launcher: true });
    const dev = c.dev("alpha");
    await dev.until(WEB_STARTED);
    process.kill(JSON.parse(readFileSync(apiRecord(c), "utf8")).pid, "SIGKILL");
    assert.equal(await dev.ended, 1, dev.output());
    assert.deepEqual(await dev.left(), []);
  });
});
