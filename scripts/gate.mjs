#!/usr/bin/env node
/**
 * The static gate: everything that must pass before a change may commit, in one command.
 *
 *   pnpm gate                    # every step, stopping at the first failure
 *   pnpm gate --fast             # skip the production web build, for quick iteration
 *   pnpm gate --only web         # one area: api | web | engine
 *   pnpm gate --changed          # only the steps the changed paths can break
 *   pnpm gate --changed --plan         # say which steps --changed would run, run nothing
 *
 * The API half builds the solution and runs every backend test project. Its integration
 * tests need the PostgreSQL named in appsettings.Testing.json — an unreachable database is
 * a failed gate, never a skipped step, because a gate that passes without running the tests
 * says nothing. The web half is lint, typecheck and unit tests (vitest and eslint both pass
 * on code that fails `tsc`, so all three run), then the production build. The engine half
 * is the framework's own tests and the hook tests.
 *
 * `--changed` is what verify runs. Each step below names the paths that can break it, and
 * only the steps a changed path reaches run: a backend change does not lint the web app, and
 * a documentation change runs nothing. The paths come from the file verify writes
 * (GATE_CHANGED_PATHS_FILE), else from the working tree. A changed path that no step watches
 * and `INERT` does not name runs the whole gate — an unlisted file is never assumed harmless.
 * GATE_FULL=1 (what `pnpm verify --full` sets) ignores `--changed`.
 */
import { existsSync, readdirSync, readFileSync, writeFileSync } from "node:fs";
import { join, relative } from "node:path";
import { workingTreePaths } from "./lib/changed-paths.mjs";
import { selectGateSteps } from "./lib/gate-scope.mjs";
import { runSync, scriptArgs } from "./lib/proc.mjs";
import { APPS, REPO_ROOT } from "./lib/project-config.mjs";

const argv = scriptArgs();
const FAST = argv.includes("--fast");
const CHANGED = argv.includes("--changed") && process.env.GATE_FULL !== "1";
const PLAN = argv.includes("--plan");
const onlyAt = argv.indexOf("--only");
const ONLY = onlyAt >= 0 ? argv[onlyAt + 1] : null;

const TOOL = join(REPO_ROOT, "tool");

/**
 * Every application in the checkout (agentic.config.json `apps`), with the paths and watch
 * patterns its steps use. A generated project has one, and its steps keep their plain names
 * ("backend tests"); with several, each app's steps are suffixed with its name, so a report
 * says which app failed.
 */
const escapeRe = (s) => s.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
const MULTI = APPS.length > 1;
const apps = APPS.map((app) => {
  const backend = escapeRe(app.backend.replace(/\\/g, "/").replace(/\/+$/, ""));
  const web = escapeRe(app.web.replace(/\\/g, "/").replace(/\/+$/, ""));
  return {
    ...app,
    label: (name) => (MULTI ? `${name} [${app.name}]` : name),
    tests: join(REPO_ROOT, app.backend, "Tests"),
    webDir: join(REPO_ROOT, app.web),
    backendRe: new RegExp(`^${backend}/`),
    // The shipped translation files are embedded in the API, so they still rebuild it, but only the
    // resource-store tests read them — a change to them alone does not run the whole backend suite.
    resourcesRe: new RegExp(`^${backend}/Source/Features/Localization/Core/Resources/`),
    testsRe: new RegExp(`^${backend}/(?!Source/Features/Localization/Core/Resources/)`),
    appSettingsRe: new RegExp(`^${backend}/Source/appsettings[^/]*\\.json$`),
    webRe: new RegExp(`^${web}/`),
    // What Dependabot updates in this app. Only here: elsewhere such a file is watched by no step, and so runs them all.
    manifestsRe: new RegExp(`^(?:${backend}|${web})/(?:.*/)?(?:[^/]+\\.csproj|pnpm-lock\\.yaml|[^/]*dockerfile[^/]*)$`, "i"),
  };
});

/** Test projects of any tooling under `tool/` — a `*.Tests` directory each. None in most checkouts. */
const toolTestDirs = existsSync(TOOL)
  ? readdirSync(TOOL, { withFileTypes: true })
      .filter((d) => d.isDirectory() && d.name.endsWith(".Tests"))
      .map((d) => join("tool", d.name))
  : [];

/** The solution at the root when there is one, else the first app's test project (which builds its API). */
function buildTarget() {
  const solution = readdirSync(REPO_ROOT).find((f) => /\.slnx?$/.test(f));
  return solution ?? relative(REPO_ROOT, apps[0].tests);
}

// --- what each step can be broken by ---------------------------------------------------
// A path belongs in a step's list when a change to it can make that step fail. Reads across
// areas count: the web's locale tests read the API's resource files, the tool's tests read
// the template's appsettings.json and lay out the agentic layer (with its copies, a template's
// overlay and the sync script) as the generator does, and the hooks import the engine's config reader.
const DOTNET_SHARED = [
  /^global\.json$/,
  /^[^/]+\.slnx?$/,
  /^Directory\.[^/]+$/,
  /^\.config\/dotnet-tools\.json$/,
  /^\.editorconfig$/,
];
const DOTNET = [...apps.map((a) => a.backendRe), ...DOTNET_SHARED];
// The deployment's files: engine tests run the backup scripts and hold the compose files and
// .env.docker.example to each other, and the tool's tests look for the Dockerfiles and compose files.
const DEPLOY = [/^docker\//, /(^|\/)docker-compose[^/]*\.ya?ml$/, /(^|\/)\.env\.docker\.example$/, /^src\/[^/]+\/overlay\/docker\//];
// What dependabot.yml's directories are held to, by the engine tests and the tool's.
const MANIFESTS = [...apps.map((a) => a.manifestsRe), /^tool\/.*\.csproj$/];
const TOOL_PATHS = [
  ...DEPLOY,
  ...MANIFESTS,
  /^tool\//,
  /^global\.json$/,
  /^[^/]+\.slnx?$/,
  ...apps.map((a) => a.appSettingsRe),
  /^\.(?:claude|agents|codex|opencode)\//,
  /^(?:opencode|agentic\.config)\.json$/,
  /^\.agents-sync\.json$/,
  /^\.mcp\.json$/,
  /^scripts\//,
  /^src\/[^/]+\/overlay\//,
  /^\.github\//,
];
// The engine tests read the agentic layer's instruction files, an overlay's too (harness-neutral wording), and
// every AGENTS.md (whether Codex can read them whole), hold the GitHub workflows to pinned actions, and
// hold dependabot.yml to the directories that have a project, lockfile, Dockerfile or compose file.
const ENGINE = [...DEPLOY, ...MANIFESTS, /^\.github\//, /^scripts\//, /^agentic\.config\.json$/, /^package(-lock)?\.json$/, /^\.mcp\.json$/, /^(?:src\/[^/]+\/overlay\/)?\.claude\/(commands|agents|skills)\//, /(^|\/)AGENTS\.md$/];
const HOOKS = [/^\.claude\/hooks\//, /^\.codex\/hooks\.json$/, /^\.opencode\/plugins\//, /^scripts\/agents\/harness-files\//, /^\.agents-sync\.json$/, /^\.claude\/settings\.json$/, /^\.claude\/statusline\.mjs$/, /^scripts\/lib\//, /^agentic\.config\.json$/];

/** Paths no step needs to see: prose, run records, editor settings. */
const INERT = [
  /\.md$/,
  /^docs\//,
  /^specs\//,
  /^\.agent-runs\//,
  /^\.claude\/memory\//,
  /^\.claude\/settings\.local\.json$/,
  /^\.vscode\//,
  /^\.git(ignore|attributes)$/,
  /^LICENSE$/,
  /\.DotSettings(\.user)?$/,
  /^\.envrc$/,
];

/** One app's backend test steps. */
const apiTestSteps = (app) => [
  {
    area: "api",
    name: app.label("backend tests"),
    cmd: "dotnet",
    args: ["test", "--project", relative(REPO_ROOT, app.tests), "--no-build"],
    watches: [app.testsRe, ...DOTNET_SHARED],
  },
  {
    area: "api",
    name: app.label("backend resource tests"),
    cmd: "dotnet",
    args: ["test", "--project", relative(REPO_ROOT, app.tests), "--no-build", "--filter-class", "*LocalizationResourceStoreTests"],
    watches: [app.resourcesRe],
    // Covered already when the whole suite runs.
    supersededBy: app.label("backend tests"),
  },
];

/** One app's web steps, before the engine's (all but the production build). */
const webSteps = (app) => {
  const WEB_PATHS = [app.webRe];
  const WEB_TESTS = [...WEB_PATHS, app.resourcesRe];
  return [
    {
      area: "web",
      name: app.label("pnpm install"),
      cmd: "pnpm",
      args: ["install", "--frozen-lockfile"],
      cwd: app.webDir,
      watches: WEB_TESTS,
      // Only on a fresh checkout — a session cannot always type it, and without it every
      // later web step fails for a reason that has nothing to do with the change.
      when: () => !existsSync(join(app.webDir, "node_modules")),
    },
    { area: "web", name: app.label("eslint"), cmd: "pnpm", args: ["lint"], cwd: app.webDir, watches: WEB_PATHS },
    { area: "web", name: app.label("tsc --noEmit"), cmd: "pnpm", args: ["exec", "tsc", "--noEmit"], cwd: app.webDir, watches: WEB_PATHS },
    { area: "web", name: app.label("vitest"), cmd: "pnpm", args: ["test"], cwd: app.webDir, watches: WEB_TESTS },
  ];
};

/** Each step: the area it belongs to, what it is called, how to run it, and what it watches. */
const steps = [
  {
    area: "api",
    name: "dotnet build",
    cmd: "dotnet",
    args: ["build", buildTarget(), "-nologo", "-v", "q"],
    watches: DOTNET,
    // A running API from this checkout holds its bin/ open, and on Windows the build then
    // fails with MSB3027 for a reason that has nothing to do with the change.
    before: () => runSync("node", ["scripts/stop-api.mjs"], { cwd: REPO_ROOT, stdio: "inherit" }),
  },
  ...apps.flatMap(apiTestSteps),
  ...toolTestDirs.map((dir) => ({ area: "api", name: `tests: ${dir}`, cmd: "dotnet", args: ["test", "--project", dir], watches: TOOL_PATHS })),
  ...apps.flatMap(webSteps),
  { area: "engine", name: "engine tests", cmd: "node", args: ["scripts/test.mjs"], watches: ENGINE },
  { area: "engine", name: "hook tests", cmd: "node", args: [".claude/hooks/hook-tests.mjs"], watches: HOOKS },
  // The Codex and OpenCode copies must match .claude/: a source edited without a sync, or a copy
  // edited by hand, fails here (scripts/agents-sync.mjs).
  {
    area: "engine",
    name: "agents sync",
    cmd: "node",
    args: ["scripts/agents-sync.mjs", "--check"],
    watches: [/^\.claude\//, /^\.agents\//, /^\.agents-sync\.json$/, /^scripts\/agents\/harness-files\//, /^\.codex\//, /^\.opencode\//, /^opencode\.json$/, /^src\/[^/]+\/overlay\/\.(?:claude|agents|codex|opencode)\//, /^\.mcp\.json$/, /(^|\/)AGENTS\.md$/, /^agentic\.config\.json$/, /^scripts\/(agents-sync\.mjs|lib\/(agents-sync|harness-config)\.mjs)$/],
  },
  ...apps.map((app) => ({
    area: "web",
    name: app.label("next build"),
    cmd: "pnpm",
    args: ["build"],
    cwd: app.webDir,
    watches: [app.webRe],
    when: () => !FAST,
  })),
];

/** The paths `--changed` judges: the list verify wrote, else the working tree. */
function changedPaths() {
  const file = process.env.GATE_CHANGED_PATHS_FILE;
  if (file && existsSync(file)) {
    return readFileSync(file, "utf8")
      .split("\n")
      .map((p) => p.trim())
      .filter(Boolean);
  }
  return workingTreePaths(REPO_ROOT);
}

const runnable = steps.filter((s) => (!ONLY || s.area === ONLY) && (!s.when || s.when()));
let planned = runnable;
if (CHANGED) {
  const scope = selectGateSteps(runnable, changedPaths(), { inert: INERT });
  console.log(`gate --changed: ${scope.reason}.`);
  for (const p of scope.unknown.slice(0, 8)) console.log(`  unwatched: ${p}`);
  planned = scope.steps;
}
planned = planned.filter((s) => !s.supersededBy || !planned.some((o) => o.name === s.supersededBy));

if (PLAN) {
  console.log(planned.length ? planned.map((s) => `  would run: ${s.name}`).join("\n") : "  would run: nothing");
  process.exit(0);
}

const results = [];
for (const step of planned) {
  console.log(`\n=== gate: ${step.name} ===`);
  const started = Date.now();
  step.before?.();
  const res = runSync(step.cmd, step.args, { cwd: step.cwd ?? REPO_ROOT, stdio: "inherit" });
  const seconds = ((Date.now() - started) / 1000).toFixed(1);
  const ok = res.status === 0;
  results.push({ name: step.name, ok, seconds });
  if (!ok) break;
}

console.log("\n=== gate summary ===");
for (const r of results) console.log(`  ${r.ok ? "PASS" : "FAIL"}  ${r.name}  (${r.seconds}s)`);
const skipped = runnable.filter((s) => !planned.includes(s)).map((s) => s.name);
if (skipped.length) console.log(`  skipped, nothing they watch changed: ${skipped.join(", ")}`);
// What ran, for the caller that asked: verify reads it to time each step and to know whether
// this gate just built the API, so the live check can start it without compiling it again.
if (process.env.GATE_REPORT_FILE) {
  try {
    writeFileSync(process.env.GATE_REPORT_FILE, JSON.stringify({ steps: results, skipped }));
  } catch {
    /* a report nobody can write is a report nobody reads; the gate's own verdict stands */
  }
}
const failed = results.find((r) => !r.ok);
if (failed) {
  console.log(`\nThe gate failed at "${failed.name}". Nothing after it ran.`);
  process.exit(1);
}
console.log(`\nThe gate passed (${results.length} step(s)${FAST ? ", production web build skipped" : ""}).`);
