/**
 * The backup service's shell scripts (docker/backup), run with PostgreSQL's tools and rclone
 * faked: what a run writes, what retention removes, when a copy goes off-site and what a restore
 * refuses. The compose files' backup service is held to its rules here too.
 */
import test from "node:test";
import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { chmodSync, existsSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, statSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { REPO_ROOT } from "../lib/project-config.mjs";

const SCRIPTS = join(REPO_ROOT, "docker", "backup");
// The scripts run in a Linux image: they need a POSIX shell and GNU (or busybox) date and tar.
const linux = { skip: process.platform !== "linux" && "needs Linux's sh, date and tar" };

const FAKES = {
  pg_dump: 'for a in "$@"; do case $a in --file=*) echo dump >"${a#--file=}" ;; esac; done; exit ${FAKE_DUMP_STATUS:-0}',
  pg_restore: 'case "$*" in *--dbname=*) exit ${FAKE_RESTORE_STATUS:-0} ;; esac',
  // A script on stdin is logged, and fails when it holds what FAKE_SQL_FAILS names.
  psql: 'case "$*" in *"-f -") sql=$(cat); printf "%s\\n" "$sql" >>"$FAKE/sql"; case $sql in *"${FAKE_SQL_FAILS:-never}"*) exit 1 ;; esac; exit 0 ;; esac; echo ${FAKE_TABLES:-0}',
  dropdb: "exit 0",
  createdb: "exit 0",
  rclone: 'env | grep "^RCLONE_" | sort >>"$FAKE/rclone-env"; exit ${FAKE_RCLONE_STATUS:-0}',
};

/** A scratch backup volume with the two source folders, and the fakes first on PATH. */
function sandbox(t) {
  const dir = mkdtempSync(join(tmpdir(), "efn-backup-"));
  t.after(() => rmSync(dir, { recursive: true, force: true }));
  const paths = Object.fromEntries(["bin", "backups", "uploads", "keys", "restoreUploads", "restoreKeys"].map((n) => [n, join(dir, n)]));
  for (const path of Object.values(paths)) mkdirSync(path);
  writeFileSync(join(paths.uploads, "photo.txt"), "a file");
  writeFileSync(join(paths.keys, "key-1.xml"), "<key/>");
  const calls = join(dir, "calls");
  writeFileSync(calls, "");
  for (const [name, body] of Object.entries(FAKES)) {
    writeFileSync(join(paths.bin, name), `#!/bin/sh\nprintf '%s %s\\n' ${name} "$*" >>"${calls}"\n${body}\n`);
    chmodSync(join(paths.bin, name), 0o755);
  }
  const env = {
    PATH: `${paths.bin}:${process.env.PATH}`,
    FAKE: dir,
    BACKUP_DIR: paths.backups,
    UPLOADS_DIR: paths.uploads,
    KEYS_DIR: paths.keys,
    RESTORE_UPLOADS_DIR: paths.restoreUploads,
    RESTORE_KEYS_DIR: paths.restoreKeys,
    PGDATABASE: "shop",
  };
  const sh = (args, extra = {}) => {
    const run = spawnSync("sh", args, { encoding: "utf8", env: { ...env, ...extra } });
    return { status: run.status, output: `${run.stdout}${run.stderr}` };
  };
  return {
    dir,
    ...paths,
    run: (script, args = [], extra) => sh([join(SCRIPTS, script), ...args], extra),
    lib: (body, extra) => sh(["-c", `set -eu; . "${join(SCRIPTS, "lib.sh")}"; ${body}`], extra),
    calls: () => readFileSync(calls, "utf8").split("\n").filter(Boolean),
    list: () => readdirSync(paths.backups).sort(),
  };
}

const NAME = /^\d{8}T\d{6}Z$/;
const S3 = {
  BACKUP_S3_ENDPOINT: "https://s3.example.com",
  BACKUP_S3_BUCKET: "bucket/shop",
  BACKUP_S3_ACCESS_KEY: "access-key-value",
  BACKUP_S3_SECRET_KEY: "secret-key-value",
};

test("a run writes a dump and two tars, readable by their owner only", linux, (t) => {
  const box = sandbox(t);
  const { status, output } = box.run("backup-now");
  assert.equal(status, 0, output);
  const [name, ...others] = box.list();
  assert.match(name, NAME);
  assert.deepEqual(others, []);
  assert.deepEqual(readdirSync(join(box.backups, name)).sort(), ["database.dump", "keys.tar.gz", "uploads.tar.gz"]);
  for (const file of readdirSync(join(box.backups, name))) assert.equal(statSync(join(box.backups, name, file)).mode & 0o077, 0, file);
  assert.ok(box.calls().some((c) => c.startsWith("pg_dump --format=custom ")));
  const listed = spawnSync("tar", ["-tzf", join(box.backups, name, "uploads.tar.gz")], { encoding: "utf8" });
  assert.match(listed.stdout, /photo\.txt/);
});

test("with no S3 settings the run says the backup stays local and never calls rclone", linux, (t) => {
  const box = sandbox(t);
  const { status, output } = box.run("backup-now");
  assert.equal(status, 0, output);
  assert.match(output, /stay local/);
  assert.doesNotMatch(output, /warning/);
  assert.ok(!box.calls().some((c) => c.startsWith("rclone")));
});

test("with some S3 settings missing the run fails, naming them, after the local backup is written", linux, (t) => {
  const box = sandbox(t);
  const { status, output } = box.run("backup-now", [], { ...S3, BACKUP_S3_SECRET_KEY: "" });
  assert.equal(status, 1, output);
  assert.match(output, /not set: BACKUP_S3_SECRET_KEY\./);
  assert.ok(!box.calls().some((c) => c.startsWith("rclone")));
  assert.ok(existsSync(join(box.backups, ".failed")));
  assert.equal(box.list().filter((n) => NAME.test(n)).length, 1);
});

test("a plain http endpoint is refused, and one with no scheme is used", linux, (t) => {
  const box = sandbox(t);
  for (const endpoint of ["http://s3.example.com", "HTTP://s3.example.com"]) {
    const { status, output } = box.run("backup-now", [], { ...S3, BACKUP_S3_ENDPOINT: endpoint });
    assert.equal(status, 1, output);
    assert.match(output, /must start with https/);
    assert.ok(existsSync(join(box.backups, ".failed")));
    spawnSync("sleep", ["1.1"]);
  }
  assert.ok(!box.calls().some((c) => c.startsWith("rclone")));
  assert.equal(box.run("backup-now", [], { ...S3, BACKUP_S3_ENDPOINT: "s3.example.com" }).status, 0);
  assert.ok(box.calls().some((c) => c.startsWith("rclone copy ")));
});

test("a run that finds another's partial folder under its name leaves it", linux, (t) => {
  const box = sandbox(t);
  writeFileSync(join(box.bin, "date"), "#!/bin/sh\necho 20260101T020000Z\n");
  chmodSync(join(box.bin, "date"), 0o755);
  const other = join(box.backups, ".partial-20260101T020000Z");
  mkdirSync(other);
  writeFileSync(join(other, "database.dump"), "the other run's");
  const { status, output } = box.run("backup-now");
  assert.equal(status, 1, output);
  assert.ok(existsSync(join(other, "database.dump")));
});

test("with all four set the backup is copied, the keys through the environment only", linux, (t) => {
  const box = sandbox(t);
  const { status, output } = box.run("backup-now", [], S3);
  assert.equal(status, 0, output);
  const [name] = box.list();
  assert.ok(box.calls().includes(`rclone copy ${box.backups}/${name} offsite:bucket/shop/${name}`));
  assert.doesNotMatch(box.calls().join("\n") + output, /access-key-value|secret-key-value/);
  const given = readFileSync(join(box.dir, "rclone-env"), "utf8");
  assert.match(given, /^RCLONE_CONFIG_OFFSITE_ACCESS_KEY_ID=access-key-value$/m);
  assert.match(given, /^RCLONE_CONFIG_OFFSITE_SECRET_ACCESS_KEY=secret-key-value$/m);
  assert.match(given, /^RCLONE_CONFIG_OFFSITE_ENDPOINT=https:\/\/s3\.example\.com$/m);
});

test("a failed upload fails the run, keeps the local copy and leaves the marker the healthcheck reads", linux, (t) => {
  const box = sandbox(t);
  const failed = box.run("backup-now", [], { ...S3, FAKE_RCLONE_STATUS: "1" });
  assert.equal(failed.status, 1, failed.output);
  assert.deepEqual(box.list().filter((n) => !NAME.test(n)), [".failed"]);
  assert.equal(box.list().filter((n) => NAME.test(n)).length, 1);
  spawnSync("sleep", ["1.1"]); // the next name is a second later
  assert.equal(box.run("backup-now", [], S3).status, 0);
  assert.ok(!existsSync(join(box.backups, ".failed")));
});

test("a failed dump leaves no half backup, prunes nothing and marks the run", linux, (t) => {
  const box = sandbox(t);
  mkdirSync(join(box.backups, "20000101T020000Z"));
  mkdirSync(join(box.backups, "20000102T020000Z"));
  const { status, output } = box.run("backup-now", [], { FAKE_DUMP_STATUS: "1" });
  assert.equal(status, 1, output);
  assert.deepEqual(box.list(), [".failed", "20000101T020000Z", "20000102T020000Z"]);
});

test("retention removes backups older than the days kept, never the newest, and nothing else", linux, (t) => {
  const box = sandbox(t);
  const now = Date.UTC(2026, 2, 20, 2, 0, 0) / 1000;
  for (const name of ["20260301T020000Z", "20260306T015959Z", "20260306T020000Z", "20260319T020000Z", "notes"]) {
    mkdirSync(join(box.backups, name));
  }
  assert.equal(box.lib(`prune_backups ${now}`).status, 0);
  assert.deepEqual(box.list(), ["20260306T020000Z", "20260319T020000Z", "notes"]);
  // Every one is older than a day: the newest stays.
  assert.equal(box.lib(`prune_backups ${now + 86400 * 100}`, { BACKUP_RETENTION_DAYS: "1" }).status, 0);
  assert.deepEqual(box.list(), ["20260319T020000Z", "notes"]);
});

test("a retention that is not a whole number of days stops the run before it writes", linux, (t) => {
  const box = sandbox(t);
  for (const days of ["0", "00", "-1", "two"]) {
    const { status, output } = box.run("backup-now", [], { BACKUP_RETENTION_DAYS: days });
    assert.equal(status, 1, days);
    assert.match(output, /BACKUP_RETENTION_DAYS/);
  }
  assert.ok(!box.calls().some((c) => c.startsWith("pg_dump")));
});

test("a retention written with a leading zero is a decimal number of days", linux, (t) => {
  const box = sandbox(t);
  const now = Date.UTC(2026, 2, 20, 2, 0, 0) / 1000;
  for (const name of ["20260311T020000Z", "20260312T020000Z", "20260319T020000Z"]) mkdirSync(join(box.backups, name));
  const { status, output } = box.lib(`check_retention; prune_backups ${now}`, { BACKUP_RETENTION_DAYS: "08" });
  assert.equal(status, 0, output);
  assert.deepEqual(box.list(), ["20260312T020000Z", "20260319T020000Z"]);
});

test("the schedule is the next HH:MM in UTC, and anything else is refused", linux, (t) => {
  const box = sandbox(t);
  const at = (hours, minutes) => Date.UTC(2026, 0, 5, hours, minutes) / 1000;
  const wait = (schedule, now) => box.lib(`seconds_until ${schedule} ${now}`).output.trim();
  assert.equal(wait("02:00", at(1, 0)), "3600");
  assert.equal(wait("02:00", at(3, 0)), String(23 * 3600));
  assert.equal(wait("02:00", at(2, 0)), "86400");
  assert.equal(wait("09:08", at(9, 0)), "480");
  for (const bad of ["2:00", "24:00", "02:60", "'0 2 * * *'"]) {
    const { status, output } = box.lib(`seconds_until ${bad} 0`);
    assert.equal(status, 1, bad);
    assert.match(output, /HH:MM/);
  }
});

/** A sandbox holding one backup, with the calls it took to make it forgotten. */
function backedUp(t) {
  const box = sandbox(t);
  assert.equal(box.run("backup-now").status, 0);
  writeFileSync(join(box.restoreUploads, "stale.txt"), "stale");
  writeFileSync(join(box.dir, "calls"), "");
  return box;
}
const changed = (calls) => calls.filter((c) => /^(dropdb|createdb|pg_restore --dbname)/.test(c));

test("a restore refuses a database that has tables, changing nothing", linux, (t) => {
  const box = backedUp(t);
  const { status, output } = box.run("restore-backup", [], { FAKE_TABLES: "12" });
  assert.equal(status, 1);
  assert.match(output, /12 tables.*--replace/);
  assert.deepEqual(changed(box.calls()), []);
  assert.deepEqual(readdirSync(box.restoreUploads), ["stale.txt"]);
  assert.deepEqual(readdirSync(box.restoreKeys), []);
});

test("a restore into an empty database brings back the dump, the files and the keys, deleting nothing", linux, (t) => {
  const box = backedUp(t);
  const { status, output } = box.run("restore-backup");
  assert.equal(status, 0, output);
  assert.deepEqual(changed(box.calls()).map((c) => c.split(" ")[0]), ["pg_restore"]);
  assert.match(changed(box.calls())[0], /--single-transaction --exit-on-error/);
  assert.deepEqual(readdirSync(box.restoreUploads).sort(), ["photo.txt", "stale.txt"]);
  assert.deepEqual(readdirSync(box.restoreKeys), ["key-1.xml"]);
});

const sqlRun = (box) => (existsSync(join(box.dir, "sql")) ? readFileSync(join(box.dir, "sql"), "utf8") : "");

test("--replace restores into a database of its own, swaps it in, then empties and refills the volumes", linux, (t) => {
  const box = backedUp(t);
  const { status, output } = box.run("restore-backup", ["--replace", box.list()[0]], { FAKE_TABLES: "12" });
  assert.equal(status, 0, output);
  assert.deepEqual(changed(box.calls()).filter((c) => !c.includes("--if-exists")), [
    "createdb efn_restore_incoming",
    `pg_restore --dbname=efn_restore_incoming --no-owner --no-privileges --single-transaction --exit-on-error ${box.backups}/${box.list()[0]}/database.dump`,
    "dropdb --force efn_restore_replaced",
  ]);
  assert.ok(!changed(box.calls()).some((c) => /^dropdb .* shop$/.test(c)));
  assert.match(sqlRun(box), /RENAME TO :"replaced";\nALTER DATABASE :"incoming" RENAME TO :"live";/);
  assert.deepEqual(readdirSync(box.restoreUploads), ["photo.txt"]);
});

test("a --replace whose restore fails leaves the live database and the files as they were", linux, (t) => {
  const box = backedUp(t);
  const { status, output } = box.run("restore-backup", ["--replace"], { FAKE_TABLES: "12", FAKE_RESTORE_STATUS: "1" });
  assert.equal(status, 1, output);
  assert.match(output, /pg_restore failed; the database shop and the files are as they were/);
  assert.equal(sqlRun(box), "");
  assert.equal(changed(box.calls()).at(-1), "dropdb --force --if-exists efn_restore_incoming");
  assert.ok(!changed(box.calls()).some((c) => /^dropdb .* shop$/.test(c)));
  assert.deepEqual(readdirSync(box.restoreUploads), ["stale.txt"]);
});

test("a --replace whose swap fails lets connections back in and drops only the restored copy", linux, (t) => {
  const box = backedUp(t);
  const { status, output } = box.run("restore-backup", ["--replace"], { FAKE_TABLES: "12", FAKE_SQL_FAILS: "RENAME" });
  assert.equal(status, 1, output);
  assert.match(output, /could not swap .*as they were/);
  assert.match(sqlRun(box), /ALLOW_CONNECTIONS true;\n$/);
  assert.equal(changed(box.calls()).at(-1), "dropdb --force --if-exists efn_restore_incoming");
  assert.deepEqual(readdirSync(box.restoreUploads), ["stale.txt"]);
});

test("a restore is refused before anything changes when the backup or the mounts are unusable", linux, (t) => {
  const box = backedUp(t);
  const [name] = box.list();
  const unmounted = box.run("restore-backup", ["--replace"], { RESTORE_KEYS_DIR: join(box.dir, "none") });
  assert.equal(unmounted.status, 1);
  assert.match(unmounted.output, /-v api-keys:\/restore\/keys/);
  writeFileSync(join(box.backups, name, "keys.tar.gz"), "not a tar");
  const damaged = box.run("restore-backup", ["--replace"]);
  assert.equal(damaged.status, 1);
  assert.match(damaged.output, /keys\.tar\.gz cannot be read/);
  assert.deepEqual(changed(box.calls()), []);
  assert.deepEqual(readdirSync(box.restoreUploads), ["stale.txt"]);
});

// --- the compose files ---------------------------------------------------------------------

const DIRS = [REPO_ROOT, join(REPO_ROOT, "src", "user-facing", "overlay")].filter((d) => existsSync(join(d, "docker-compose.prod.yml")));

test("every stack's backup service reads the volumes only, is limited, and holds no other secret", () => {
  for (const dir of DIRS) {
    for (const file of ["docker-compose.prod.yml", "docker-compose.coolify.yml"]) {
      const text = readFileSync(join(dir, file), "utf8").replace(/\r\n/g, "\n");
      const service = /^ {2}backup:\n((?: {4}.*\n|\n)+)/m.exec(text)?.[1];
      assert.ok(service, `${dir}/${file} has no backup service`);
      assert.match(service, /dockerfile: backup\.Dockerfile/);
      assert.match(service, /- api-uploads:\/data\/uploads:ro\n {6}- api-keys:\/data\/keys:ro\n {6}- backups:\/backups\n/);
      assert.match(service, /condition: service_healthy/);
      assert.match(service, /healthcheck:[\s\S]*memory: 256M\n {4}logging: \*logging/);
      assert.doesNotMatch(service, /JWT|SMTP|REDIS|SEED|ports:/);
    }
  }
});

test("the backup image's base is the database's own, pinned by digest", () => {
  const image = /^FROM (postgres:17-alpine@sha256:[0-9a-f]{64})$/m.exec(readFileSync(join(REPO_ROOT, "docker", "backup.Dockerfile"), "utf8"))?.[1];
  assert.ok(image);
  for (const dir of DIRS) assert.ok(readFileSync(join(dir, "docker-compose.prod.yml"), "utf8").includes(`image: ${image}`));
});

test("the proxy image Coolify builds is the compose files' own, pinned by digest", () => {
  const image = /^FROM (caddy:2-alpine@sha256:[0-9a-f]{64})$/m.exec(readFileSync(join(REPO_ROOT, "docker", "coolify-proxy.Dockerfile"), "utf8"))?.[1];
  assert.ok(image);
  for (const dir of DIRS) assert.ok(readFileSync(join(dir, "docker-compose.prod.yml"), "utf8").includes(`image: ${image}`));
});
