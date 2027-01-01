import { strict as assert } from "node:assert";
import { rmSync } from "node:fs";
import { createServer } from "node:http";
import { join } from "node:path";
import { describe, test } from "node:test";
import { IS_WINDOWS } from "../lib/proc.mjs";
import { scriptCheckout } from "./script-checkout.mjs";

/** What `pnpm dev` prints once it has started the web app, the last thing it starts. */
const WEB_STARTED = /\[web\] listening/;
/** Its API has started and its proxy is up, and it waits for the API to answer. */
const WAITING = /^(?=[\s\S]*\[api\] building)(?=[\s\S]*\[proxy\] dev-proxy)/;

describe("pnpm dev", { concurrency: 3 }, () => {
  test("stops everything and says what answered when another checkout's API takes its port", async (t) => {
    const c = await scriptCheckout(t);
    c.write("no-answer", "");
    const dev = c.dev("alpha");
    await dev.until(WAITING);
    const other = createServer((_, res) => res.end(JSON.stringify({ repoRoot: "/another/checkout" })));
    await new Promise((resolve, reject) => other.once("error", reject).listen(c.port, "localhost", resolve));
    t.after(() => {
      other.close();
      other.closeAllConnections();
    });
    assert.equal(await dev.ended, 1, dev.output());
    assert.match(dev.output(), new RegExp(`something else answered on :${c.port}: it is serving /another/checkout`));
    assert.doesNotMatch(dev.output(), WEB_STARTED);
    assert.ok(dev.seen() >= 2);
    assert.deepEqual(await dev.left(), []);
  });

  test("stops everything and names the app when another app's API takes its port", async (t) => {
    const c = await scriptCheckout(t);
    c.write("no-answer", "");
    const dev = c.dev("alpha");
    await dev.until(WAITING);
    rmSync(join(c.root, "no-answer"));
    const other = await c.startApi("beta");
    assert.equal(await dev.ended, 1, dev.output());
    assert.match(dev.output(), /it is the API of beta, not of alpha/);
    assert.doesNotMatch(dev.output(), WEB_STARTED);
    assert.deepEqual(await dev.left(), []);
    assert.deepEqual(c.running(), [other]);
  });

  test("starts the web app once its API answers, and Ctrl+C leaves nothing running", async (t) => {
    const c = await scriptCheckout(t);
    c.write("slow-start", "");
    const dev = c.dev("beta");
    await dev.until(WEB_STARTED);
    assert.match(dev.output(), /\[api\] listening[\s\S]*the API is up; starting the web app[\s\S]*\[web\] listening/);
    // The API, the proxy and the web app.
    assert.ok(dev.seen() >= 3);
    dev.interrupt();
    // Windows has no SIGINT to send to one process: it is ended outright, and what it ran stays.
    if (IS_WINDOWS) return;
    assert.equal(await dev.ended, 0, dev.output());
    assert.deepEqual(await dev.left(), []);
  });

  test("stops the rest when its API exits, with the API's exit code", async (t) => {
    const c = await scriptCheckout(t);
    c.write("die-alpha", "");
    const dev = c.dev("alpha");
    assert.equal(await dev.ended, 3, dev.output());
    assert.match(dev.output(), /api exited with code 3; stopping the rest/);
    assert.doesNotMatch(dev.output(), WEB_STARTED);
  });

  test("starts the web app with a warning when its API has not answered in time", async (t) => {
    const c = await scriptCheckout(t);
    c.write("no-answer", "");
    const dev = c.dev("alpha", { LOCAL_API_WAIT_SECONDS: "1" });
    await dev.until(WEB_STARTED);
    assert.match(dev.output(), /warning: the API did not come up: no answer within 1 second; starting the web app anyway/);
    assert.deepEqual(c.running().map((s) => s.app), ["alpha"]);
  });
});
