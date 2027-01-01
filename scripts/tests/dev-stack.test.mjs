import { strict as assert } from "node:assert";
import { test } from "node:test";

import { isAppProcessOf, isStackProxy, isStackWeb, lockVerdict, logTail, stackReuseVerdict, stackUrls, webAnswered, webEnv } from "../lib/dev-stack.mjs";

const NOW = Date.parse("2026-11-23T10:00:00Z");
const record = (overrides = {}) => ({
  app: "multi-tenant",
  repoRoot: "D:/repo",
  pids: { api: 10, proxy: 11, web: 12 },
  startedAt: "2026-11-23T09:50:00Z",
  ...overrides,
});
const alive = () => true;

test("webEnv points next dev at the proxy and the API, and a value already set wins", () => {
  assert.deepEqual(webEnv({ webPort: 3002, proxyPort: 3003, apiPort: 5001 }), {
    PORT: "3002",
    DEV_PROXY_PORT: "3003",
    NEXT_PUBLIC_API_URL: "/api",
    API_INTERNAL_URL: "http://localhost:5001/api",
  });
  assert.equal(webEnv({ webPort: 1, proxyPort: 2, apiPort: 3, env: { API_INTERNAL_URL: "http://api/api" } }).API_INTERNAL_URL, "http://api/api");
});

test("stackUrls names each dev host on the proxy's port", () => {
  assert.deepEqual(stackUrls(["app.localhost", "default.localhost"], 3005), ["http://app.localhost:3005", "http://default.localhost:3005"]);
  assert.deepEqual(stackUrls(undefined, 3000), ["http://localhost:3000"]);
});

test("a live, young stack of this checkout and app is reused", () => {
  assert.equal(stackReuseVerdict(record(), { repoRoot: "d:\\repo\\", app: "multi-tenant", isOurs: alive, now: NOW }).reuse, true);
});

test("a stack is replaced when anything about it no longer holds", () => {
  const opts = { repoRoot: "D:/repo", app: "multi-tenant", isOurs: alive, now: NOW };
  assert.equal(stackReuseVerdict(null, opts).reuse, false);
  assert.match(stackReuseVerdict(record({ repoRoot: "D:/other" }), opts).reason, /belongs to D:\/other/);
  assert.match(stackReuseVerdict(record({ app: "user-facing" }), opts).reason, /runs user-facing/);
  assert.match(stackReuseVerdict(record(), { ...opts, isOurs: (name) => name !== "web" }).reason, /the web of the recorded stack is no longer running/);
  assert.match(stackReuseVerdict(record({ pids: {} }), opts).reason, /no longer running/);
  // What a `down` leaves recorded when one process would not stop.
  assert.match(stackReuseVerdict(record({ pids: { api: 10 } }), opts).reason, /no longer running/);
  assert.match(stackReuseVerdict(record({ startedAt: "2026-11-23T09:00:00Z" }), opts).reason, /older than 30 minutes/);
  assert.match(stackReuseVerdict(record({ startedAt: "soon" }), opts).reason, /no start time/);
});

test("a page answer means the app is up unless the proxy says an upstream is down", () => {
  assert.equal(webAnswered(200), true);
  assert.equal(webAnswered(307), true);
  assert.equal(webAnswered(404), true);
  assert.equal(webAnswered(502), false);
  assert.equal(webAnswered(0), false);
});

test("logTail keeps the last lines of a log", () => {
  assert.equal(logTail("a\r\nb\nc\n\n", 2), "b\nc");
});

test("a lock held by a running stack up is waited for; a dead or unreadable one is taken over", () => {
  assert.equal(lockVerdict({ pid: 42 }, (pid) => pid === 42), "wait");
  assert.equal(lockVerdict({ pid: 42 }, () => false), "take-over");
  assert.equal(lockVerdict(null, () => true), "take-over");
  assert.equal(lockVerdict({ pid: "42" }, () => true), "take-over");
});

test("isAppProcessOf matches this checkout's dev launcher, proxy, API launcher and next dev, and nothing else", () => {
  const opts = { root: String.raw`D:\Repo`, webDirs: ["src/app/frontend/web"], windows: true, selfPids: [99] };
  const is = (commandLine, pid = 1) => isAppProcessOf({ pid, commandLine }, opts);
  // Started by an absolute path, as dev.mjs and stack.mjs start them; any case on Windows.
  assert.equal(is(String.raw`cmd.exe /d /s /c "node D:\Repo\scripts\dev-proxy.mjs --port 3000"`), true);
  assert.equal(is(String.raw`node d:\repo\scripts\serve-api.mjs`), true);
  assert.equal(is("node D:/Repo/scripts/dev.mjs --api-only"), true);
  // next dev through the pnpm shim (a `..` in the path) and the stack's direct start; not next build.
  assert.equal(is(String.raw`node "D:\Repo\src\app\frontend\web\node_modules\.bin\..\.pnpm\next@16\node_modules\next\dist\bin\next" dev`), true);
  assert.equal(is(String.raw`node D:\Repo\src\app\frontend\web\node_modules\next\dist\bin\next dev --port 3001`), true);
  assert.equal(is(String.raw`node D:\Repo\src\app\frontend\web\node_modules\next\dist\bin\next build`), false);
  // pnpm's relative start names no checkout, so only the launcher's own record can claim it.
  assert.equal(is("node  scripts/dev.mjs"), false);
  // Another checkout, a sibling whose name starts the same, the engine's own scripts, the caller.
  assert.equal(is(String.raw`node D:\Other\scripts\dev-proxy.mjs`), false);
  assert.equal(is(String.raw`node D:\Repo2\scripts\dev-proxy.mjs`), false);
  assert.equal(is(String.raw`node D:\Repo\scripts\verify.mjs`), false);
  assert.equal(is(String.raw`node D:\Repo\scripts\dev-proxy.mjs`, 99), false);
  // POSIX paths are case-sensitive.
  assert.equal(isAppProcessOf({ pid: 1, commandLine: "node /repo/scripts/dev-proxy.mjs" }, { root: "/repo", windows: false }), true);
  assert.equal(isAppProcessOf({ pid: 1, commandLine: "node /Repo/scripts/dev-proxy.mjs" }, { root: "/repo", windows: false }), false);
});

test("isStackProxy matches the proxy of this checkout on the recorded port only", () => {
  const is = (commandLine, port = 3002) => isStackProxy({ pid: 1, commandLine }, { root: "/repo", port, windows: false });
  assert.equal(is("/usr/bin/node /repo/scripts/dev-proxy.mjs --port 3002 --api 5001 --web 3003"), true);
  // The developer's own proxy, another checkout's, a path that merely ends the same way.
  assert.equal(is("/usr/bin/node /repo/scripts/dev-proxy.mjs --port 30020 --api 5001 --web 3003"), false);
  assert.equal(is("/usr/bin/node /repo/scripts/dev-proxy.mjs --port 3000 --api 3002 --web 3001"), false);
  assert.equal(is("/usr/bin/node /other/scripts/dev-proxy.mjs --port 3002 --api 5001 --web 3003"), false);
  assert.equal(is("/usr/bin/node /backup/repo/scripts/dev-proxy.mjs --port 3002 --api 5001 --web 3003"), false);
  assert.equal(is("vim notes.txt"), false);
  assert.equal(isStackProxy(undefined, { root: "/repo", port: 3002 }), false);
  const quoted = String.raw`"C:\Program Files\nodejs\node.exe" "D:\My Repo\scripts\dev-proxy.mjs" --port 3002 --api 5001 --web 3003`;
  assert.equal(isStackProxy({ pid: 1, commandLine: quoted }, { root: String.raw`d:\my repo`, port: 3002, windows: true }), true);
});

test("isStackWeb matches next dev of the app recorded, and the pnpm dev that runs it", () => {
  const next = "node /repo/apps/a/web/node_modules/next/dist/bin/next dev";
  const is = (commandLine, below = []) => {
    const p = { pid: 1, ppid: 0, commandLine };
    return isStackWeb(p, { root: "/repo", webDir: "apps/a/web", processes: [p, ...below], windows: false });
  };
  assert.equal(is(next), true);
  assert.equal(is("node /repo/node_modules/next/dist/bin/next dev"), true, "hoisted to the checkout's root");
  assert.equal(is("node /repo/apps/b/web/node_modules/next/dist/bin/next dev"), false);
  assert.equal(is("node /repo/apps/a/web/node_modules/next/dist/bin/next build"), false);
  assert.equal(is("node /backup/repo/apps/a/web/node_modules/next/dist/bin/next dev"), false);

  const shell = { pid: 2, ppid: 1, commandLine: "sh -c next dev" };
  assert.equal(is("node /usr/lib/node_modules/pnpm/bin/pnpm.cjs dev", [shell, { pid: 3, ppid: 2, commandLine: next }]), true);
  assert.equal(is("pnpm dev", [shell, { pid: 3, ppid: 2, commandLine: next.replace("/repo/", "/other/") }]), false);
  assert.equal(is("pnpm dev", [{ pid: 3, ppid: 9, commandLine: next }]), false, "a next dev that is not below it");
  assert.equal(is("bash", [{ pid: 3, ppid: 1, commandLine: next }]), false, "another parent of a next dev");

  const cmd = { pid: 1, ppid: 0, commandLine: String.raw`C:\WINDOWS\system32\cmd.exe /d /s /c "pnpm dev"` };
  const below = { pid: 3, ppid: 1, commandLine: String.raw`"node" "D:\Repo\apps\a\web\node_modules\.bin\..\next\dist\bin\next" dev` };
  assert.equal(isStackWeb(cmd, { root: String.raw`d:\repo`, webDir: "apps/a/web", processes: [cmd, below], windows: true }), true);
});
