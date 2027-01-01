import { strict as assert } from "node:assert";
import { chmodSync, existsSync, mkdirSync, readFileSync } from "node:fs";
import { delimiter, join } from "node:path";
import { describe, test } from "node:test";
import { isPortFree } from "../lib/dev-ports.mjs";
import { IS_WINDOWS } from "../lib/proc.mjs";
import { appEntry, freePort, isRunning, scriptCheckout } from "./script-checkout.mjs";

const IDLE = "console.log('up'); setInterval(() => {}, 1000);";

/** A program that has nothing to do with the checkout. */
const unrelated = (c) => c.spawnNode(["-e", IDLE]);

/** The three processes of a stack, started with the command lines `stack up` gives them, and their ports. */
async function startStackProcesses(c, app) {
  const { web } = appEntry(app);
  const ports = { api: await freePort(), proxy: await freePort(), web: await freePort() };
  c.addNext(web);
  const pids = {
    api: await c.spawnNode([join(c.root, "scripts/serve-api.mjs"), "--app", app], {
      extraEnv: { PORT: String(ports.api) },
    }),
    proxy: await c.spawnNode([
      join(c.root, "scripts/dev-proxy.mjs"),
      ...["--port", ports.proxy, "--api", ports.api, "--web", ports.web].map(String),
    ]),
    web: await c.spawnNode([join(c.root, web, "node_modules/next/dist/bin/next"), "dev"], {
      cwd: web,
      extraEnv: { PORT: String(ports.web) },
    }),
  };
  return { pids, ports };
}

describe("stack down stops only what the stack started", { concurrency: 5 }, () => {
  for (const name of ["api", "proxy", "web"]) {
    test(`an unrelated process recorded as the ${name} is left alone and named, and the others are stopped`, async (t) => {
      const c = await scriptCheckout(t);
      const { pids, ports } = await startStackProcesses(c, "beta");
      const other = await unrelated(c);
      c.recordStack("beta", { ...pids, [name]: other }, ports);
      const { code, output } = await c.stack(["down"]);
      assert.equal(code, 0, output);
      assert.equal(isRunning(other), true);
      assert.match(output, new RegExp(`${name} \\(pid ${other}\\)`));
      assert.doesNotMatch(output, new RegExp(`stopped ${name} `));
      for (const [own, pid] of Object.entries(pids).filter(([n]) => n !== name)) {
        assert.match(output, new RegExp(`^stack: stopped ${own} \\(pid ${pid}\\)\\.$`, "m"));
        assert.equal(isRunning(pid), false, own);
      }
      assert.equal(c.stackRecord(), null);
    });
  }

  test("a process that has gone is not reported as stopped, and its record is dropped", async (t) => {
    const c = await scriptCheckout(t);
    const { pids, ports } = await startStackProcesses(c, "beta");
    const gone = await c.run("-e", "console.log(process.pid)");
    c.recordStack("beta", { ...pids, web: Number(gone.output) }, ports);
    const { code, output } = await c.stack(["down"]);
    assert.equal(code, 0, output);
    assert.doesNotMatch(output, /stopped web /);
    assert.equal(c.stackRecord(), null);
    assert.equal(isRunning(pids.web), true);
  });

  test("the API of the app recorded is stopped with its own record, and another API's record stays", async (t) => {
    const c = await scriptCheckout(t);
    const other = await c.startApi("alpha");
    const { pids, ports } = await startStackProcesses(c, "beta");
    c.recordStack("beta", pids, ports);
    assert.equal((await c.stack(["down"])).code, 0);
    assert.deepEqual(c.running(), [other]);
    assert.equal(existsSync(join(c.root, `.agent-runs/api-${ports.api}.json`)), false);
    assert.equal(existsSync(join(c.root, `.agent-runs/api-${other.port}.json`)), true);
  });

  test("an API run from an app's separate build folder is stopped", async (t) => {
    const c = await scriptCheckout(t);
    c.write(".agent-runs/api-bin/beta/Backend.dll", IDLE);
    const api = await c.spawnNode([join(c.root, ".agent-runs/api-bin/beta/Backend.dll"), "--urls", "http://localhost:1"]);
    c.recordStack("beta", { api }, { api: 1 });
    const { code, output } = await c.stack(["down"]);
    assert.equal(code, 0, output);
    assert.match(output, new RegExp(`stopped api \\(pid ${api}\\)`));
    assert.equal(isRunning(api), false);
  });

  test("down returns only once a slow process has gone and its port is free", async (t) => {
    const c = await scriptCheckout(t);
    const { pids, ports } = await startStackProcesses(c, "beta");
    c.write("slow-exit", "");
    c.recordStack("beta", pids, ports);
    const { code, output } = await c.stack(["down"]);
    assert.equal(code, 0, output);
    for (const name of ["api", "proxy", "web"]) {
      assert.equal(isRunning(pids[name]), false, name);
      assert.equal(await isPortFree(ports[name]), true, name);
    }
  });

  // A process of several threads that is ending reads as a zombie with no command line (`Zl`) while the others, and
  // its sockets, are still there.
  test("a recorded process on its way out is waited for", { skip: IS_WINDOWS }, async (t) => {
    const c = await scriptCheckout(t);
    c.write(
      ".agent-runs/api-bin/beta/Backend.dll",
      'console.log("up"); setInterval(() => require("fs").existsSync("leave") && setTimeout(() => process.exit(0), 1500), 50);',
    );
    const api = await c.spawnNode([join(c.root, ".agent-runs/api-bin/beta/Backend.dll")]);
    c.write("bin/ps", `#!/bin/sh\nPATH='${process.env.PATH}' ps "$@" | sed -E 's/^( *${api} +[0-9]+ +[0-9]+ ).*/\\1Zl [node] <defunct>/'\n`);
    chmodSync(join(c.root, "bin/ps"), 0o755);
    c.recordStack("beta", { api }, { api: 1 });
    c.write("leave", "");
    const { code, output } = await c.stack(["down"], { PATH: `${join(c.root, "bin")}${delimiter}${process.env.PATH}` });
    assert.equal(code, 0, output);
    assert.equal(isRunning(api), false);
    assert.doesNotMatch(output, /something else/);
    assert.equal(c.stackRecord(), null);
  });

  // Windows ends a process outright, so nothing there can outlive being told to stop.
  test("a process that does not stop is named and stays recorded, and both commands fail", { skip: IS_WINDOWS }, async (t) => {
    const c = await scriptCheckout(t);
    // Its command line changes each time it is told, so it is never proven to be the same process and not forced.
    c.write(".agent-runs/api-bin/beta/Backend.dll", `let told = 0; process.on("SIGTERM", () => (process.title = "node " + __dirname + "/" + ++told)); ${IDLE}`);
    const { pids, ports } = await startStackProcesses(c, "beta");
    const api = await c.spawnNode([join(c.root, ".agent-runs/api-bin/beta/Backend.dll")]);
    c.recordStack("beta", { ...pids, api }, ports);
    const env = { AGENT_STACK_STOP_SECONDS: "1" };
    const down = await c.stack(["down"], env);
    assert.equal(down.code, 1, down.output);
    assert.doesNotMatch(down.output, /stopped api /);
    assert.match(down.output, new RegExp(`api \\(pid ${api}\\).*still running`));
    assert.match(down.output, /stopped proxy /);
    assert.deepEqual(c.stackRecord().pids, { api });

    const up = await c.stack(["up", "--app", "beta"], env);
    assert.equal(up.code, 1, up.output);
    assert.match(up.output, /could not be stopped/);
    assert.deepEqual(c.stackRecord().pids, { api });

    const stop = await c.runWith(env, "scripts/stop-app.mjs");
    assert.equal(stop.code, 1, stop.output);
    assert.match(stop.output, new RegExp(`pid ${api}`));
  });

  test("when processes cannot be listed nothing is stopped, the record is kept, and both commands fail", { skip: IS_WINDOWS }, async (t) => {
    const c = await scriptCheckout(t);
    const { pids, ports } = await startStackProcesses(c, "beta");
    c.recordStack("beta", pids, ports);
    c.write("bin/ps", "#!/bin/sh\nexit 1\n");
    chmodSync(join(c.root, "bin/ps"), 0o755);
    const env = { PATH: `${join(c.root, "bin")}${delimiter}${process.env.PATH}` };
    for (const command of ["scripts/stack.mjs", "scripts/stop-app.mjs"]) {
      const { code, output } = await c.runWith(env, command, ...(command.includes("stack") ? ["down"] : []));
      assert.equal(code, 1, output);
      assert.match(output, /could not list processes/);
      assert.doesNotMatch(output, /nothing of this checkout/);
      assert.deepEqual(Object.values(pids).map(isRunning), [true, true, true]);
      assert.deepEqual(c.stackRecord().pids, pids);
    }
  });

  test("pnpm stop succeeds and counts the stack's processes once", async (t) => {
    const c = await scriptCheckout(t);
    const { pids, ports } = await startStackProcesses(c, "beta");
    c.write(".agent-runs/api-bin/beta/Backend.dll", IDLE);
    const api = await c.spawnNode([join(c.root, ".agent-runs/api-bin/beta/Backend.dll")]);
    c.recordStack("beta", { ...pids, api }, ports);
    const { code, output } = await c.run("scripts/stop-app.mjs");
    assert.equal(code, 0, output);
    // The proxy, the web app and the launcher by their command lines, the API of the stack through its record.
    assert.match(output, /^stop-app: stopped 4 process\(es\)\.$/m);
    assert.deepEqual([...Object.values(pids), api].map(isRunning), [false, false, false, false]);
  });

  for (const name of ["proxy", "web"]) {
    test(`a stack whose recorded ${name} pid belongs to something else is replaced, and that is left alone`, async (t) => {
      const c = await scriptCheckout(t);
      const { pids, ports } = await startStackProcesses(c, "beta");
      const other = await unrelated(c);
      c.recordStack("beta", { ...pids, [name]: other }, ports);
      const { code, output } = await c.stack(["up", "--app", "beta"]);
      assert.equal(code, 0, output);
      assert.doesNotMatch(output, /reusing it/);
      assert.notEqual(c.stackRecord().pids[name], other);
      assert.equal(isRunning(other), true);
      assert.equal((await c.stack(["down"])).code, 0);
    });
  }

  test("the API of a stack up that ended right after starting it is found by down", async (t) => {
    const c = await scriptCheckout(t);
    const proxy = await freePort();
    mkdirSync(join(c.root, `.agent-runs/stack-${proxy}-proxy.log`), { recursive: true }); // the proxy cannot start
    const up = await c.stack(["up", "--app", "beta"], { DEV_PROXY_PORT: String(proxy) });
    assert.notEqual(up.code, 0, up.output);
    const down = await c.stack(["down"]);
    assert.match(down.output, /stopped api/);
    for (const { pid } of c.started()) assert.equal(isRunning(pid), false);
  });

  test("a stack replaced for its old source comes back on its own ports", async (t) => {
    const c = await scriptCheckout(t);
    c.addNext(appEntry("beta").web);
    c.write("slow-exit", "");
    const first = await c.stack(["up", "--app", "beta"]);
    assert.equal(first.code, 0, first.output);
    const before = c.stackRecord();
    c.edit("beta");
    const second = await c.stack(["up", "--app", "beta"]);
    assert.equal(second.code, 0, second.output);
    const after = c.stackRecord();
    assert.deepEqual(after.ports, before.ports);
    assert.deepEqual(Object.values(before.pids).map(isRunning), [false, false, false]);
    assert.equal((await c.stack(["down"])).code, 0);
    assert.deepEqual(Object.values(after.pids).map(isRunning), [false, false, false]);
  });

  test("a stack replaced because a process died comes back on its own ports, past the usual ones", async (t) => {
    const c = await scriptCheckout(t);
    c.addNext(appEntry("beta").web);
    const { pids, ports } = await startStackProcesses(c, "beta");
    const gone = await c.run("-e", "console.log(process.pid)");
    c.recordStack("beta", { ...pids, web: Number(gone.output) }, { ...ports, web: await freePort() });
    const recorded = c.stackRecord().ports;
    const { code, output } = await c.stack(["up", "--app", "beta"]);
    assert.equal(code, 0, output);
    assert.deepEqual(c.stackRecord().ports, recorded);
    assert.equal((await c.stack(["down"])).code, 0);
  });

  // Windows runs pnpm through a shell, which a stub on PATH does not stand in for.
  test("a web app started through pnpm is stopped with the next dev below it", { skip: IS_WINDOWS }, async (t) => {
    const c = await scriptCheckout(t);
    const { web } = appEntry("beta");
    c.addNext("."); // hoisted, so the web app's own node_modules does not hold it
    c.write(`${web}/node_modules/.keep`, "");
    c.write("bin/pnpm", `#!/usr/bin/env node
      const next = ${JSON.stringify(join(c.root, "node_modules/next/dist/bin/next"))};
      const child = require("node:child_process").spawn(process.execPath, [next, ...process.argv.slice(2)], { stdio: "inherit" });
      require("node:fs").writeFileSync(${JSON.stringify(join(c.root, "next.pid"))}, String(child.pid));
      child.on("exit", () => process.exit(0));
    `);
    chmodSync(join(c.root, "bin/pnpm"), 0o755);
    const up = await c.stack(["up", "--app", "beta"], { PATH: `${join(c.root, "bin")}${delimiter}${process.env.PATH}` });
    assert.equal(up.code, 0, up.output);
    const pid = c.stackRecord().pids.web;
    const next = Number(readFileSync(join(c.root, "next.pid"), "utf8"));
    const down = await c.stack(["down"]);
    assert.equal(down.code, 0, down.output);
    assert.match(down.output, new RegExp(`stopped web \\(pid ${pid}\\)`));
    assert.deepEqual([pid, next].map(isRunning), [false, false]);
  });
});
