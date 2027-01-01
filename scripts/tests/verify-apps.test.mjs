import { strict as assert } from "node:assert";
import { readFileSync, readdirSync } from "node:fs";
import { join } from "node:path";
import { describe, test } from "node:test";
import { IS_WINDOWS } from "../lib/proc.mjs";
import { config } from "../lib/project-config.mjs";
import { freePort, scriptCheckout } from "./script-checkout.mjs";

/** The apps the live check reached, in order. */
const reached = (output) => [...output.matchAll(/^live check reached (\w+)$/gm)].map((m) => m[1]);

describe("verify checks every app a change touches", { concurrency: 3 }, () => {
  test("a change to the second app starts and checks that app, and stops it", async (t) => {
    const c = await scriptCheckout(t);
    c.edit("beta");
    const { code, output } = await c.verify("--autostart");
    assert.equal(code, 0, output);
    assert.deepEqual(reached(output), ["beta"]);
    assert.match(output, /✓ live \(beta\)/);
    assert.deepEqual([...new Set(c.probed())], ["beta"]);
    assert.deepEqual(c.running(), []);
  });

  test("a running API of another app is neither adopted nor stopped", async (t) => {
    const c = await scriptCheckout(t);
    c.edit("beta");
    const other = await c.startApi("alpha");
    const { code, output } = await c.verify("--autostart");
    assert.equal(code, 0, output);
    assert.deepEqual(reached(output), ["beta"]);
    assert.deepEqual(c.running(), [other]);
  });

  test("a change to both apps checks both, one after the other, in the config's order", async (t) => {
    const c = await scriptCheckout(t);
    c.edit("beta");
    c.edit("alpha");
    const { code, output } = await c.verify("--autostart");
    assert.equal(code, 0, output);
    assert.deepEqual(reached(output), ["alpha", "beta"]);
    assert.deepEqual([...new Set(c.probed())], ["alpha", "beta"]);
    // The first was stopped before the second started, or its port would not have been free again.
    assert.deepEqual(c.started().map((s) => [s.app, s.port]), [["alpha", c.port], ["beta", c.port]]);
    assert.deepEqual(c.running(), []);
  });

  test("when one app's check fails the other is still checked, and the run fails", async (t) => {
    const c = await scriptCheckout(t);
    c.edit("alpha");
    c.edit("beta");
    c.write("fail-alpha", "");
    const { code, output } = await c.verify("--autostart");
    assert.equal(code, 1, output);
    assert.deepEqual(reached(output), ["alpha", "beta"]);
    assert.match(output, /✗ live \(alpha\)/);
    assert.match(output, /✓ live \(beta\)/);
    assert.deepEqual(c.running(), []);
  });

  test("a file outside every app counts for them all, and a check that needs no local API runs once", async (t) => {
    const c = await scriptCheckout(t, {
      checks: [
        { name: "live", when: ["^shared/"], run: "node live-check.mjs {{api}}", needsService: true },
        { name: "static", when: ["^shared/"], run: "node --eval console.log('static-check-ran')" },
      ],
    });
    c.write("shared/build.props", "x");
    const { code, output } = await c.verify("--autostart");
    assert.equal(code, 0, output);
    assert.deepEqual(reached(output), ["alpha", "beta"]);
    assert.equal(output.match(/^static-check-ran$/gm)?.length, 1, output);
    assert.match(output, /✓ static$/m);
  });

  test("a source file moved from one app to the other counts for both", async (t) => {
    const c = await scriptCheckout(t);
    c.write("apps/alpha/backend/Source/Moved.cs", "a file long enough for git to see that it only moved\n".repeat(5));
    c.git("add", ".");
    c.git("commit", "-q", "-m", "before");
    c.git("switch", "-q", "-c", "work");
    c.git("mv", "apps/alpha/backend/Source/Moved.cs", "apps/beta/backend/Source/Moved.cs");
    const staged = await c.verify("--autostart");
    assert.deepEqual(reached(staged.output), ["alpha", "beta"], staged.output);
    c.git("commit", "-q", "-m", "moved");
    const committed = await c.verify("--autostart");
    assert.deepEqual(reached(committed.output), ["alpha", "beta"], committed.output);
  });

  test("a running API of the wanted app on current source is adopted and left running", async (t) => {
    const c = await scriptCheckout(t);
    c.edit("beta");
    const own = await c.startApi("beta");
    const { code, output } = await c.verify();
    assert.equal(code, 0, output);
    assert.deepEqual(reached(output), ["beta"]);
    assert.deepEqual(c.started(), [own]);
    assert.deepEqual(c.running(), [own]);
  });

  test("a stale API of the wanted app is replaced on the same port", async (t) => {
    const c = await scriptCheckout(t);
    await c.startApi("beta");
    c.edit("beta");
    const { code, output } = await c.verify("--autostart");
    assert.equal(code, 0, output);
    assert.deepEqual(reached(output), ["beta"]);
    assert.deepEqual(c.started().map((s) => s.port), [c.port, c.port]);
    assert.deepEqual(c.running(), []);
  });

  test("without --autostart, a running API of another app fails the check and is left alone", async (t) => {
    const c = await scriptCheckout(t);
    c.edit("beta");
    const other = await c.startApi("alpha");
    const { code, output } = await c.verify();
    assert.equal(code, 1, output);
    assert.deepEqual(reached(output), []);
    assert.match(output, /it is the API of alpha, not of beta/);
    assert.deepEqual(c.running(), [other]);
  });

  test("with --api, the app that server serves is checked and the one it does not serve fails", async (t) => {
    const c = await scriptCheckout(t);
    c.edit("alpha");
    c.edit("beta");
    // The default port's API is the other app's: the verdict must be about the server that was named.
    const first = await c.startApi("alpha");
    const named = await c.startApi("beta", await freePort());
    const { code, output } = await c.verify("--autostart", "--api", `http://localhost:${named.port}`);
    assert.equal(code, 1, output);
    assert.deepEqual(reached(output), ["beta"]);
    assert.match(output, /✗ live \(alpha\)/);
    assert.match(output, /✓ live \(beta\)/);
    assert.deepEqual(c.running(), [first, named]);
  });

  test("with --api and nothing serving there, the check fails and nothing is started", async (t) => {
    const c = await scriptCheckout(t);
    c.edit("beta");
    const { code, output } = await c.verify("--autostart", "--api", `http://localhost:${c.port}`);
    assert.equal(code, 1, output);
    assert.deepEqual(c.started(), []);
  });

  test("--keep-stack leaves each app's API up", async (t) => {
    const c = await scriptCheckout(t);
    c.edit("alpha");
    c.edit("beta");
    const { code, output } = await c.verify("--autostart", "--keep-stack");
    assert.equal(code, 0, output);
    assert.deepEqual(reached(output), ["alpha", "beta"]);
    const left = c.running();
    assert.deepEqual(left.map((s) => s.app), ["alpha", "beta"]);
    // The command it prints for each one stops that one.
    const commands = [...output.matchAll(/`node (scripts\/local-api\.mjs down [^`]+)`/g)].map((m) => m[1].split(" "));
    assert.equal(commands.length, 2, output);
    assert.equal((await c.run(...commands[0])).code, 0);
    assert.deepEqual(c.running(), [left[1]]);
    assert.equal((await c.run(...commands[1])).code, 0);
    assert.deepEqual(c.running(), []);
  });

  test("an API that dies while starting fails that app's check, and the next app is still checked", async (t) => {
    const c = await scriptCheckout(t);
    c.edit("alpha");
    c.edit("beta");
    c.write("die-alpha", "");
    const { code, output } = await c.verify("--autostart");
    assert.equal(code, 1, output);
    assert.deepEqual(reached(output), ["beta"]);
    assert.match(output, /the stub API of alpha cannot start/);
    assert.match(output, /\[FAIL\] live \(alpha\) — .*its process exited/);
    assert.deepEqual(c.running(), []);
  });

  // Windows ends a process outright, so nothing there can outlive being told to stop.
  test("an API verify started that does not stop fails the run", { skip: IS_WINDOWS }, async (t) => {
    const c = await scriptCheckout(t);
    c.edit("beta");
    c.write("no-exit", "");
    c.write("disguise", "");
    const { code, output } = await c.verifyWith({ LOCAL_API_STOP_SECONDS: "1" }, "--autostart");
    assert.equal(code, 1, output);
    assert.match(output, /✓ live \(beta\)/);
    assert.match(output, /✗ stop the local API \(beta\)/);
    assert.match(output, new RegExp(`pid ${c.started()[0].pid}.*still running`));
  });

  test("the start is told when the gate has just built what it runs, and only then", async (t) => {
    const c = await scriptCheckout(t);
    c.edit("beta");
    const log = () => readFileSync(join(c.root, `.agent-runs/api-${c.port}.log`), "utf8");
    assert.equal((await c.verify("--autostart")).code, 0);
    assert.match(log(), /building first/);
    c.write("gate-steps", JSON.stringify([config.verify.service.prebuiltBy]));
    assert.equal((await c.verify("--autostart")).code, 0);
    assert.match(log(), /starting the build it was given/);
  });

  test("--json prints nothing but the summary, with the reason a local API could not be used", async (t) => {
    const c = await scriptCheckout(t);
    c.edit("beta");
    const { code, stdout } = await c.verify("--json");
    assert.equal(code, 1, stdout);
    const live = JSON.parse(stdout).results.find((r) => r.name === "live (beta)");
    assert.equal(live.status, "fail");
    assert.match(live.detail, /nothing is serving at .*--autostart/);
  });

  test("the API has one record, which goes with it", async (t) => {
    const c = await scriptCheckout(t);
    c.edit("beta");
    const records = () => readdirSync(join(c.root, ".agent-runs")).filter((f) => f.endsWith(".json"));
    assert.equal((await c.verify("--autostart", "--keep-stack")).code, 0);
    assert.deepEqual(records(), [`api-${c.port}.json`]);
    assert.equal((await c.localApi("down", "beta")).code, 0);
    assert.deepEqual(records(), []);
  });

  test("a checkout with one app does not name it in the results", async (t) => {
    const c = await scriptCheckout(t, { apps: ["only"] });
    c.edit("only");
    const { code, output } = await c.verify("--autostart");
    assert.equal(code, 0, output);
    assert.deepEqual(reached(output), ["only"]);
    assert.match(output, /✓ live$/m);
  });
});
