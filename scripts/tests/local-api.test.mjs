import { strict as assert } from "node:assert";
import { existsSync, readFileSync, rmSync } from "node:fs";
import { createServer } from "node:http";
import { createServer as createTcpServer } from "node:net";
import { join } from "node:path";
import { setTimeout as sleep } from "node:timers/promises";
import { describe, test } from "node:test";
import { IS_WINDOWS } from "../lib/proc.mjs";
import { freePort, isRunning, scriptCheckout } from "./script-checkout.mjs";

const recordOf = (c, port) => join(c.root, `.agent-runs/api-${port}.json`);
const answer = (result) => {
  assert.equal(result.code, 0, result.output);
  return JSON.parse(result.stdout);
};
/** The line a caller shows for a failure. */
const reason = (result) => {
  assert.equal(result.code, 1, result.output);
  assert.equal(result.stdout, "");
  return result.stderr.trim().split("\n").at(-1);
};

/** Wait for `done()`, which a broken command would never bring about. */
async function until(done) {
  for (let i = 0; i < 200; i++) {
    if (done()) return;
    await sleep(50);
  }
  throw new Error("it did not happen within 10 seconds");
}

/** Serve `body` as every answer on `port`, from this process, until the test ends. */
async function serve(t, port, body) {
  const server = createServer((_, res) => res.end(body));
  await new Promise((resolve, reject) => server.once("error", reject).listen(port, "localhost", resolve));
  t.after(() => {
    server.close();
    server.closeAllConnections();
  });
}

describe("local-api up", { concurrency: 4 }, () => {
  test("starts the app's API on the port, says where it is, and a second up adopts it", async (t) => {
    const c = await scriptCheckout(t);
    const first = await c.localApi("up", "beta");
    assert.deepEqual(answer(first), { url: `http://localhost:${c.port}`, port: c.port, started: true });
    assert.equal(first.stdout.trim().split("\n").length, 1);
    assert.deepEqual(c.running().map((s) => [s.app, s.port]), [["beta", c.port]]);
    assert.deepEqual(answer(await c.localApi("up", "beta")), { url: `http://localhost:${c.port}`, port: c.port, started: false });
    assert.equal(c.started().length, 1);
  });

  test("replaces a stale API of the app on its port", async (t) => {
    const c = await scriptCheckout(t);
    const old = await c.startApi("beta");
    c.write("slow-exit", "");
    c.edit("beta");
    assert.deepEqual(answer(await c.localApi("up", "beta")), { url: `http://localhost:${c.port}`, port: c.port, started: true });
    assert.equal(isRunning(old.pid), false);
    assert.equal(c.running().length, 1);
  });

  // The stub `dotnet` is a script with no extension, which Windows does not start.
  test("replaces a stale API under dotnet watch on its port, and leaves nothing of it", { skip: IS_WINDOWS }, async (t) => {
    const c = await scriptCheckout(t, { launcher: true });
    const launcher = await c.spawnNode([join(c.root, "scripts/serve-api.mjs"), "--app", "beta", "--watch"], { extraEnv: { PORT: String(c.port) } });
    const host = Number(readFileSync(join(c.root, "watch.pid"), "utf8"));
    const [old] = c.running();
    c.edit("beta");
    assert.deepEqual(answer(await c.localApi("up", "beta")), { url: `http://localhost:${c.port}`, port: c.port, started: true });
    assert.deepEqual([launcher, host, old.pid].map(isRunning), [false, false, false]);
    assert.equal(c.running().length, 1);
  });

  for (const [what, arrange] of [
    ["an API of another app", (c) => c.startApi("alpha")],
    [
      "an API with no record",
      async (c) => {
        const api = await c.startApi("beta");
        rmSync(recordOf(c, c.port));
        return api;
      },
    ],
  ]) {
    test(`leaves ${what} alone and starts its own on another port`, async (t) => {
      const c = await scriptCheckout(t);
      const other = await arrange(c);
      const own = answer(await c.localApi("up", "beta"));
      assert.equal(own.started, true);
      assert.notEqual(own.port, c.port);
      assert.equal(isRunning(other.pid), true);
    });
  }

  test("leaves another checkout's API alone and starts its own on another port", async (t) => {
    const c = await scriptCheckout(t);
    await serve(t, c.port, JSON.stringify({ status: "Healthy", repoRoot: "/another/checkout" }));
    const own = answer(await c.localApi("up", "beta"));
    assert.equal(own.started, true);
    assert.notEqual(own.port, c.port);
  });

  test("a port whose recorded API is alive but does not answer yet is passed over", async (t) => {
    const c = await scriptCheckout(t);
    c.write("slow-start", "");
    const slow = c.startApi("alpha");
    await until(() => existsSync(recordOf(c, c.port)));
    const own = answer(await c.localApi("up", "beta"));
    assert.notEqual(own.port, c.port);
    assert.equal(isRunning((await slow).pid), true);
  });

  test("--adopt-only adopts a current API, and starts and stops nothing otherwise", async (t) => {
    const c = await scriptCheckout(t);
    assert.match(reason(await c.localApi("up", "beta", ["--adopt-only"])), /nothing is serving at http:\/\/localhost:\d+/);
    const api = await c.startApi("beta");
    assert.equal(answer(await c.localApi("up", "beta", ["--adopt-only"])).started, false);
    assert.match(reason(await c.localApi("up", "alpha", ["--adopt-only"])), /it is the API of beta, not of alpha/);
    c.edit("beta");
    assert.match(reason(await c.localApi("up", "beta", ["--adopt-only"])), /the backend source changed after it started/);
    assert.deepEqual(c.started(), [api]);
    assert.deepEqual(c.running(), [api]);
  });

  test("--url is judged by the record of its own port, and starts nothing", async (t) => {
    const c = await scriptCheckout(t);
    const near = await c.startApi("beta");
    const named = await c.startApi("alpha", await freePort());
    const url = `http://localhost:${named.port}`;
    assert.deepEqual(answer(await c.localApi("up", "alpha", ["--url", `${url}/`])), { url, port: named.port, started: false });
    assert.match(reason(await c.localApi("up", "beta", ["--url", url])), /it is the API of alpha, not of beta/);
    assert.match(reason(await c.localApi("up", "beta", ["--url", `http://localhost:${await freePort()}`])), /nothing is serving/);
    assert.match(reason(await c.localApi("up", "beta", ["--url", "localhost"])), /not a URL/);
    assert.deepEqual(c.running(), [near, named]);
  });

  test("an API that dies while starting fails at once, with the end of its log", async (t) => {
    const c = await scriptCheckout(t);
    c.write("die-beta", "");
    const at = Date.now();
    const result = await c.localApi("up", "beta", [], { LOCAL_API_WAIT_SECONDS: "60" });
    assert.match(reason(result), /its process exited/);
    assert.ok(Date.now() - at < 30_000);
    assert.match(result.stderr, /the stub API of beta cannot start/);
    assert.equal(c.started().length, 1);
  });

  test("what a dead launcher left running is stopped too", async (t) => {
    const c = await scriptCheckout(t);
    c.write("die-beta", "");
    c.write("orphan", "");
    assert.match(reason(await c.localApi("up", "beta")), /its process exited/);
    assert.equal(c.started().length, 2);
    assert.deepEqual(c.running(), []);
  });

  test("an API that never answers fails after the wait, and is stopped", async (t) => {
    const c = await scriptCheckout(t);
    c.write("slow-start", "");
    assert.match(reason(await c.localApi("up", "beta", [], { LOCAL_API_WAIT_SECONDS: "1" })), /no answer within 1 second/);
    assert.equal(c.started().length, 1);
    assert.deepEqual(c.running(), []);
    assert.equal(existsSync(recordOf(c, c.port)), false);
  });

  for (const [what, take] of [
    ["another checkout's API", (t, port) => serve(t, port, JSON.stringify({ repoRoot: "/another/checkout" }))],
    [
      "a program that does not speak HTTP",
      async (t, port) => {
        const server = createTcpServer((socket) => socket.on("error", () => {}).destroy());
        await new Promise((resolve, reject) => server.once("error", reject).listen(port, "localhost", resolve));
        t.after(() => server.close());
      },
    ],
  ]) {
    test(`a port lost to ${what} while starting is given up for the next`, async (t) => {
      const c = await scriptCheckout(t);
      c.write("slow-start", "");
      const up = c.localApi("up", "beta");
      await until(() => c.started().length > 0);
      await take(t, c.started()[0].port);
      const own = answer(await up);
      assert.notEqual(own.port, c.port);
      assert.deepEqual(c.running().map((s) => s.port), [own.port]);
    });
  }

  test("a dependency whose probe fails while printing is down, and nothing is started or stopped", async (t) => {
    const c = await scriptCheckout(t);
    const stale = await c.startApi("beta");
    c.edit("beta");
    c.write("probe-fails", "");
    assert.match(reason(await c.localApi("up", "beta")), /database is not answering/);
    assert.deepEqual(c.running(), [stale]);
  });

  test("a dependency whose probe passes silently is up, and is asked with the app's settings", async (t) => {
    const c = await scriptCheckout(t);
    c.write("probe-silent", "");
    assert.equal(answer(await c.localApi("up", "beta")).started, true);
    assert.deepEqual(c.probed(), ["beta"]);
  });

  test("the launcher is the recorded process, and is told when the build is already made", async (t) => {
    const c = await scriptCheckout(t);
    answer(await c.localApi("up", "beta", [], { SERVICE_PREBUILT: "1" }));
    assert.equal(JSON.parse(readFileSync(recordOf(c, c.port), "utf8")).pid, c.running()[0].pid);
    assert.match(readFileSync(join(c.root, `.agent-runs/api-${c.port}.log`), "utf8"), /starting the build it was given/);
  });

  test("an unknown app or port is refused", async (t) => {
    const c = await scriptCheckout(t);
    assert.match(reason(await c.localApi("up", "gamma")), /Unknown app "gamma"/);
    assert.match(reason(await c.localApi("up", "beta", ["--port", "x"])), /--port/);
    for (const at of [["--port", "5060"], ["--url", "http://localhost:5060"]]) {
      assert.match(reason(await c.localApi("up", "beta", at)), /5060 is a port that browsers .*refuse/);
    }
  });
});

describe("local-api down", { concurrency: 4 }, () => {
  test("stops the app's API, and a second up starts one on the same port", async (t) => {
    const c = await scriptCheckout(t, { apps: ["only"] });
    c.write("slow-exit", "");
    answer(await c.localApi("up", "only"));
    const [first] = c.running();
    const down = await c.localApi("down", "only");
    assert.equal(down.code, 0, down.output);
    assert.equal(isRunning(first.pid), false);
    assert.equal(answer(await c.localApi("up", "only")).port, c.port);
    assert.equal(c.running().length, 1);
  });

  test("leaves another app's API running with its record, and fails", async (t) => {
    const c = await scriptCheckout(t);
    const other = await c.startApi("alpha");
    assert.match(reason(await c.localApi("down", "beta")), /alpha/);
    assert.deepEqual(c.running(), [other]);
    assert.equal(existsSync(recordOf(c, c.port)), true);
  });

  test("leaves alone a process that only has the recorded pid, and drops the record", async (t) => {
    const c = await scriptCheckout(t);
    const other = await c.spawnNode(["-e", "console.log('up'); setInterval(() => {}, 1000);"]);
    c.write(`.agent-runs/api-${c.port}.json`, JSON.stringify({ pid: other, port: c.port, app: "beta" }));
    const down = await c.localApi("down", "beta");
    assert.equal(down.code, 0, down.output);
    assert.match(down.output, new RegExp(`pid ${other}.*something else`));
    assert.equal(isRunning(other), true);
    assert.equal(existsSync(recordOf(c, c.port)), false);
  });

  test("with nothing recorded there is nothing to stop", async (t) => {
    const c = await scriptCheckout(t);
    const down = await c.localApi("down", "beta");
    assert.equal(down.code, 0, down.output);
  });

  // Windows ends a process outright, so nothing there can outlive being told to stop.
  test("an API that ignores being told to stop is ended", { skip: IS_WINDOWS }, async (t) => {
    const c = await scriptCheckout(t);
    const api = await c.startApi("beta");
    c.write("no-exit", "");
    const down = await c.localApi("down", "beta");
    assert.equal(down.code, 0, down.output);
    assert.match(down.output, new RegExp(`stopped api \\(pid ${api.pid}\\)`));
    assert.equal(isRunning(api.pid), false);
    assert.equal(existsSync(recordOf(c, c.port)), false);
  });

  test("a process that no longer shows itself to be the API is not ended by force, but named and kept recorded", { skip: IS_WINDOWS }, async (t) => {
    const c = await scriptCheckout(t);
    const api = await c.startApi("beta");
    c.write("no-exit", "");
    c.write("disguise", "");
    assert.match(reason(await c.localApi("down", "beta", [], { LOCAL_API_STOP_SECONDS: "1" })), new RegExp(`pid ${api.pid}.*still running`));
    assert.equal(isRunning(api.pid), true);
    assert.equal(existsSync(recordOf(c, c.port)), true);
  });
});
