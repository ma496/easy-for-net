import { strict as assert } from "node:assert";
import { spawnSync } from "node:child_process";
import { cpSync, existsSync, mkdirSync, mkdtempSync, readFileSync, realpathSync, rmSync, statSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { test } from "node:test";
import { REPO_ROOT } from "../lib/project-config.mjs";
import {
  MAX_TEST_DATABASE,
  composeProjectName,
  connectionParts,
  databaseNames,
  databasesToDrop,
  isWorktreeId,
  isolateSettings,
  pickPortBlock,
  upsertDotenv,
  withDatabase,
  worktreeId,
} from "../lib/worktree-setup.mjs";

test("an id is readable, valid and new each time", () => {
  assert.equal(worktreeId("feat/Users list", "a1b2c3"), "feat_users_l_a1b2c3");
  assert.equal(worktreeId("---", "a1b2c3"), "worktree_a1b2c3");
  assert.notEqual(worktreeId("x"), worktreeId("x"));
  for (const folder of ["x", "feat/Users list", "日本", "a".repeat(80)]) assert.ok(isWorktreeId(worktreeId(folder)), folder);
});

test("database names are distinct, and short enough for the tests' template name", () => {
  const long = "a_very_long_project_name_that_goes_on_and_on";
  const names = databaseNames([long, `${long}_uf`, long], worktreeId("a".repeat(80)));
  const all = names.flatMap((n) => [n.development, n.testing]);
  assert.equal(new Set(all).size, 6);
  assert.ok(all.every((n) => n.length <= MAX_TEST_DATABASE), all.join(" "));
});

test("only the database of a connection string changes, a quoted password included", () => {
  const cs = `Host=db;Port=5433;Database=app;Username=me;Password="a;Database=b"`;
  assert.equal(withDatabase(cs, "mine"), `Host=db;Port=5433;Username=me;Password="a;Database=b";Database=mine`);
  assert.deepEqual(connectionParts(cs), { host: "db", port: 5433, user: "me", password: "a;Database=b", database: "app" });
});

test("settings the file leaves to appsettings.json are written out, and the rest is kept", () => {
  const defaults = { ConnectionStrings: { DefaultConnection: "Host=x;Database=main" }, Hangfire: { Storage: { ConnectionString: "Host=x;Database=main" } } };
  const out = isolateSettings({ Auth: { Key: "k" }, ConnectionStrings: { Redis: "r" } }, defaults, { database: "own", redisPrefix: "p:" });
  assert.deepEqual(out, {
    Auth: { Key: "k" },
    ConnectionStrings: { Redis: "r", DefaultConnection: "Host=x;Database=own" },
    Hangfire: { Storage: { ConnectionString: "Host=x;Database=own" } },
    Redis: { InstanceName: "p:" },
  });
});

test(".env keys are replaced once, in place, and new ones added", () => {
  assert.equal(upsertDotenv("# c\nA=1\nSECRET=s\nA=2\n", { A: 9, B: 3 }), "# c\nA=9\nSECRET=s\nB=3\n");
  assert.equal(upsertDotenv("", { A: 1 }), "A=1\n");
});

test("a port block avoids the main checkout, reserved blocks and ports in use", async () => {
  const main = { proxy: 3000, web: 3001, api: 5000 };
  const free = async (port) => port !== 5020;
  assert.deepEqual(await pickPortBlock(main, [{ proxy: 3010, web: 3011, api: 5010 }], free), { proxy: 3030, web: 3031, api: 5030 });
});

test("the Compose project is the one the main checkout's folder gets", () => {
  assert.equal(composeProjectName("My.App_x-1"), "myapp_x-1");
});

test("only databases carrying the worktree's id are dropped", () => {
  const record = { id: "x_a1b2c3", databases: [{ development: "app_x_a1b2c3", testing: "app_x_a1b2c3_test" }] };
  const existing = ["app", "app_test", "app_x_a1b2c3", "app_x_a1b2c3_test", "app_x_a1b2c3_test_tpl_0123456789ab", "app_x_a1b2c4"];
  assert.deepEqual(databasesToDrop(record, existing), existing.slice(2, 5));
  assert.deepEqual(databasesToDrop({ id: "x_a1b2c3", databases: [{ development: "app", testing: "app_test" }] }, existing), []);
  assert.deepEqual(databasesToDrop({ databases: record.databases }, existing), []);
});

// --- the command, in a throwaway repository --------------------------------------------------

test("two worktrees set up at once share no database, prefix or port; a second run changes nothing", async (t) => {
  const base = realpathSync(mkdtempSync(join(tmpdir(), "worktree-setup-")));
  t.after(() => rmSync(base, { recursive: true, force: true }));
  const main = join(base, "main");
  const source = "src/backend/Source";
  const run = (cwd, cmd, args) => {
    const env = Object.fromEntries(Object.entries(process.env).filter(([k]) => !/^(GIT_|AGENTIC_CONFIG|EFN_APP)/.test(k)));
    const res = spawnSync(cmd, args, { cwd, encoding: "utf8", env });
    assert.equal(res.status, 0, `${cmd} ${args.join(" ")}: ${res.stdout}${res.stderr}`);
    return res.stdout;
  };
  const git = (...args) => run(main, "git", ["-c", "user.name=t", "-c", "user.email=t@example.com", "-c", "commit.gpgsign=false", ...args]);

  mkdirSync(join(main, source), { recursive: true });
  cpSync(join(REPO_ROOT, "scripts"), join(main, "scripts"), { recursive: true });
  mkdirSync(join(main, ".agents/skills"), { recursive: true });
  writeFileSync(join(main, ".agents/skills/keep"), "");
  writeFileSync(join(main, ".gitignore"), ".env\nappsettings.*.json\n");
  writeFileSync(join(main, "agentic.config.json"), JSON.stringify({ apps: [{ name: "app", backend: "src/backend", web: "src/frontend/web" }] }));
  writeFileSync(join(main, source, "appsettings.json"), JSON.stringify({ Redis: { InstanceName: "app:" } }));
  const settings = { ConnectionStrings: { DefaultConnection: "Host=localhost;Port=5433;Database=app;Password=hunter2" } };
  for (const e of ["Development", "Testing"]) writeFileSync(join(main, source, `appsettings.${e}.json`), JSON.stringify(settings));
  // The first block would put an API on 5060, which fetch refuses.
  writeFileSync(join(main, ".env"), "JWT_KEY=production\nDEV_POSTGRES_PORT=5433\nDEV_API_PORT=5050\n");
  git("init", "-q", "-b", "main");
  git("add", ".");
  git("commit", "-q", "-m", "x");

  const paths = ["one", "two"].map((name) => join(base, name));
  for (const p of paths) git("worktree", "add", "-q", p);
  const { spawn } = await import("node:child_process");
  const outputs = await Promise.all(
    paths.map(
      (cwd) =>
        new Promise((done) => {
          const child = spawn(process.execPath, ["scripts/worktree.mjs", "setup", "--no-install"], { cwd });
          let out = "";
          for (const s of [child.stdout, child.stderr]) s.on("data", (d) => (out += d));
          child.on("exit", (code) => done({ code, out }));
        }),
    ),
  );
  for (const { code, out } of outputs) {
    assert.equal(code, 0, out);
    assert.ok(!out.includes("hunter2"), "a secret was printed");
  }

  const read = (p) => ({
    env: readFileSync(join(p, ".env"), "utf8"),
    settings: ["Development", "Testing"].map((e) => readFileSync(join(p, source, `appsettings.${e}.json`), "utf8")),
  });
  const before = paths.map(read);
  const own = before.flatMap((w) => w.settings.map((s) => JSON.parse(s)));
  assert.equal(new Set(own.map((s) => connectionParts(s.ConnectionStrings.DefaultConnection).database)).size, 4);
  assert.equal(new Set(own.map((s) => s.Redis.InstanceName)).size, 4);
  assert.ok(own.every((s) => connectionParts(s.ConnectionStrings.DefaultConnection).password === "hunter2"));
  const ports = before.flatMap((w) => [...w.env.matchAll(/^DEV_(?:PROXY|WEB|API)_PORT=(\d+)$/gm)].map((m) => m[1]));
  assert.equal(new Set([...ports, "3000", "3001", "5050"]).size, 9);
  assert.ok(!ports.includes("5060"), ports.join(" "));
  for (const { env } of before) {
    assert.match(env, /^COMPOSE_PROJECT_NAME=main$/m);
    assert.match(env, /^DEV_POSTGRES_PORT=5433$/m);
    assert.doesNotMatch(env, /JWT_KEY/);
  }
  if (process.platform !== "win32") assert.equal(statSync(join(paths[0], ".env")).mode & 0o077, 0);

  run(paths[0], process.execPath, ["scripts/worktree.mjs", "setup", "--no-install"]);
  assert.deepEqual(read(paths[0]), before[0]);

  // A worktree given a blocked port by an earlier version: the next run moves it, and changes nothing else.
  writeFileSync(join(paths[0], ".env"), before[0].env.replace(/^DEV_API_PORT=.*$/m, "DEV_API_PORT=5060"));
  assert.match(run(paths[0], process.execPath, ["scripts/worktree.mjs", "setup", "--no-install"]), /refuse port 5060/);
  const moved = read(paths[0]);
  const apiPort = /^DEV_API_PORT=(\d+)$/m.exec(moved.env)[1];
  assert.ok(!["5050", "5060", ports[5]].includes(apiPort), apiPort);
  assert.deepEqual(moved.settings, before[0].settings);

  assert.match(run(main, process.execPath, ["scripts/worktree.mjs", "clean", "--list"]), /nothing to clean/);
  assert.equal(spawnSync(process.execPath, ["scripts/worktree.mjs", "setup"], { cwd: main }).status, 1);
  assert.ok(!existsSync(join(main, ".git", "worktree-setup.lock")));
});
