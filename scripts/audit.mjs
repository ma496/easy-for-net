#!/usr/bin/env node
/**
 * Known vulnerabilities in the packages this repository uses.
 *
 *   pnpm audit:deps
 *
 * Audits every app in agentic.config.json (`pnpm audit` on its lockfile, dev dependencies included,
 * and `dotnet list package --vulnerable` on its projects) and any project under `tool/`. High and
 * critical fail; lower severities are printed. An advisory with no usable fix is accepted for a
 * while in `audit.accepted` of agentic.config.json: `{ "id": "GHSA-…", "reason": "…", "expires":
 * "YYYY-MM-DD" }`.
 *
 * Not a step of the gate: it needs the network, and a new advisory must not turn an unrelated
 * change red. An audit that could not run fails. One limit: a NuGet package source that publishes no
 * vulnerability data (a private feed on its own) looks clean to `dotnet`, with nothing to tell it
 * apart; add nuget.org as an `<auditSources>` entry of nuget.config there.
 */
import { existsSync, readdirSync } from "node:fs";
import { join, relative } from "node:path";
import { judge, parseDotnetVulnerable, parsePnpmAudit, PNPM_AUDIT_ARGS } from "./lib/audit.mjs";
import { killTree, scriptArgs, spawnPortable } from "./lib/proc.mjs";
import { APPS, assertValidConfig, config, REPO_ROOT } from "./lib/project-config.mjs";

if (scriptArgs().includes("--help")) {
  console.log("pnpm audit:deps: fails on a high or critical vulnerability in the npm and NuGet packages used here.");
  process.exit(0);
}
assertValidConfig();

const TIMEOUT_MS = 5 * 60_000;
const SKIPPED = new Set(["bin", "obj", "node_modules"]);

/** Every .csproj below `dir`, build output aside. */
function projectsIn(dir) {
  if (!existsSync(dir)) return [];
  return readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const path = join(dir, entry.name);
    if (entry.isDirectory()) return SKIPPED.has(entry.name) ? [] : projectsIn(path);
    return entry.name.endsWith(".csproj") ? [path] : [];
  });
}

/** A command's stdout. The exit code is left to the parsers: neither tool's says what was found. */
function run(cmd, args, cwd) {
  return new Promise((resolve, reject) => {
    const child = spawnPortable(cmd, args, {
      cwd,
      stdio: ["ignore", "pipe", "pipe"],
      detached: process.platform !== "win32",
      env: { ...process.env, DOTNET_NOLOGO: "1" }, // the first-run banner would precede the JSON
    });
    let stdout = "";
    let stderr = "";
    const timer = setTimeout(() => {
      killTree(child.pid);
      reject(new Error(`${cmd} did not finish within ${TIMEOUT_MS / 60_000} minutes`));
    }, TIMEOUT_MS);
    child.stdout.on("data", (d) => (stdout += d));
    child.stderr.on("data", (d) => (stderr += d));
    child.on("error", (err) => {
      clearTimeout(timer);
      reject(err);
    });
    child.on("close", () => {
      clearTimeout(timer);
      resolve(stdout.trim() ? stdout : stderr);
    });
  });
}

async function auditWeb(dir) {
  if (!existsSync(join(REPO_ROOT, dir, "pnpm-lock.yaml"))) throw new Error("no pnpm-lock.yaml to audit");
  return parsePnpmAudit(await run("pnpm", PNPM_AUDIT_ARGS, join(REPO_ROOT, dir)));
}

async function auditProject(path) {
  return parseDotnetVulnerable(
    await run("dotnet", ["list", path, "package", "--vulnerable", "--include-transitive", "--format", "json"], REPO_ROOT),
  );
}

const results = [];
async function record(name, audit) {
  try {
    results.push({ name, findings: await audit() });
  } catch (err) {
    results.push({ name, findings: [], error: err.message });
  }
}

/** One root's projects in turn: each listing restores, and two restores must not write one obj/ at once. */
async function auditDotnet(dir, { required }) {
  const projects = projectsIn(join(REPO_ROOT, dir));
  if (projects.length === 0 && required) results.push({ name: dir, findings: [], error: "no .csproj to audit" });
  for (const path of projects) await record(relative(REPO_ROOT, path).replace(/\\/g, "/"), () => auditProject(path));
}

await Promise.all([
  ...APPS.map((app) => record(app.web, () => auditWeb(app.web))),
  ...APPS.map((app) => auditDotnet(app.backend, { required: true })),
  auditDotnet("tool", { required: false }),
]);

const accepted = config.audit.accepted;
const line = (f) => `${f.severity.padEnd(8)}  ${f.package} ${f.version}  ${f.id}${f.detail ? `  (${f.detail})` : ""}`;
let failed = false;
for (const { name, findings, error } of results.sort((a, b) => a.name.localeCompare(b.name))) {
  const verdict = judge(findings, accepted);
  const bad = Boolean(error) || verdict.failing.length > 0;
  failed ||= bad;
  console.log(`${bad ? "FAIL" : "PASS"}  ${name}`);
  if (error) console.log(`      could not be audited: ${error}`);
  for (const f of verdict.failing) console.log(`      ${line(f)}${f.expired ? `  accepted until ${f.expired}, now expired` : ""}`);
  for (const f of verdict.accepted) console.log(`      ${line(f)}  accepted until ${f.expires}: ${f.reason}`);
  for (const f of verdict.minor) console.log(`      ${line(f)}  not failing`);
}

// Only a complete audit can say an entry has become unnecessary.
if (!results.some((r) => r.error)) {
  for (const entry of judge(results.flatMap((r) => r.findings), accepted).unused) {
    console.log(`\naudit.accepted: ${entry.id} is no longer reported; remove it from agentic.config.json.`);
  }
}
console.log(failed ? "\nThe dependency audit failed." : "\nThe dependency audit passed.");
process.exit(failed ? 1 : 0);
