/**
 * The one file that knows anything about *this* repository.
 *
 * Everything else in `scripts/` is the tooling: it gates and verifies a change and runs the app.
 * The project-specific half (the apps, which checks a change demands, how the app is started for a
 * live check) lives in `agentic.config.json` at the repository root, and is read here.
 *
 * That separation is the whole point of the package. Porting the framework to another
 * repository is writing one JSON file, not editing nine scripts.
 *
 * Missing config is not fatal. The defaults below describe a repository with a `gate`
 * script, no live checks and no services, which is enough for the tooling to run;
 * a project adds only what it actually has.
 */
import { spawnSync } from "node:child_process";
import { existsSync, readFileSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { isDate } from "./audit.mjs";
import { GITHUB_LOGIN } from "./gh-account.mjs";

const HERE = dirname(fileURLToPath(import.meta.url));

/** The checkout these scripts belong to — `scripts/lib/..` twice up. */
export const REPO_ROOT = resolve(join(HERE, "..", ".."));

/**
 * Where the config is read from. `AGENTIC_CONFIG` overrides it — for a test
 * that needs a fixture config rather than the host project's own.
 */
export const CONFIG_PATH = process.env.AGENTIC_CONFIG
  ? resolve(process.env.AGENTIC_CONFIG)
  : join(REPO_ROOT, "agentic.config.json");

/**
 * What the framework assumes when the config says nothing.
 *
 * Deliberately thin: a gate command and no live checks. A default
 * that invented a service to start or a test root that does not exist would fail on the
 * first run in a way that looks like a bug in the framework rather than a missing setting.
 */
const DEFAULTS = {
  project: {
    name: "this repository",
    /** Where pull requests go. `null` means `origin/HEAD`, else `main` or `master`. */
    baseBranch: null,
    /**
     * A GitHub login `gh` acts as in every clone, whatever account `gh auth switch` made active
     * globally — exported as GH_TOKEN by the SessionStart hook and by `.envrc`
     * (`lib/gh-account.mjs`). Each developer's own `git config agentic.githubAccount` wins over
     * it, so it is only a shared default (a team bot account, say). `null` leaves `gh` on each
     * developer's chosen or global account.
     */
    githubAccount: null,
  },
  /**
   * The applications in this checkout: each an API (`backend`, holding `Source/` and `Tests/`)
   * and a web app (`web`), as repository-relative paths. A generated project has one; the
   * template repository carries one per template. The stack-specific scripts (gate, dev,
   * serve-api, the readiness probes, stop-api) read them through `selectApp`/`APPS` instead
   * of naming a path, and the first entry is the one a script uses when none is chosen.
   */
  apps: [{ name: "app", backend: "src/backend", web: "src/frontend/web" }],
  tests: {
    roots: ["tests"],
    pattern: "\\.test\\.(m?js|ts)$",
  },
  verify: {
    /** Always runs, first. Non-zero here stops everything after it. */
    gate: "pnpm gate",
    /** Extra checks, each demanded by the paths a change touched. */
    checks: [],
    /** How to start the app when a check needs it live. `null` means there is nothing to start. */
    service: null,
  },
  audit: {
    /**
     * Advisories `pnpm audit:deps` lets pass for a while because no usable fix exists:
     * `{ id: "GHSA-…", reason, expires: "YYYY-MM-DD" }`. After `expires` the advisory fails again.
     */
    accepted: [],
  },
};

function isPlainObject(value) {
  return value !== null && typeof value === "object" && !Array.isArray(value);
}

/**
 * Arrays replace rather than concatenate.
 *
 * A project that lists three checks means those three, not those three plus whatever
 * the defaults happened to contain. Merging arrays would make it impossible to *remove* a
 * default, which is the setting people most often need.
 */
function merge(base, override) {
  if (!isPlainObject(base) || !isPlainObject(override)) return override ?? base;
  const out = { ...base };
  for (const [key, value] of Object.entries(override)) {
    out[key] = isPlainObject(value) && isPlainObject(base[key]) ? merge(base[key], value) : value;
  }
  return out;
}

function readConfigFile() {
  if (!existsSync(CONFIG_PATH)) return {};
  try {
    return JSON.parse(readFileSync(CONFIG_PATH, "utf8"));
  } catch (err) {
    // Falling back to the defaults would verify less than the project asked for, in silence.
    console.error(`agentic.config.json could not be parsed: ${err.message}`);
    process.exit(2);
  }
}

export const config = merge(DEFAULTS, readConfigFile());

/** Every application in this checkout, in the order the config lists them. */
export const APPS = Array.isArray(config.apps) && config.apps.length ? config.apps : DEFAULTS.apps;

/**
 * The application a stack script acts on: the one `name` names, else `EFN_APP` from the
 * environment (so verify's service and the probes it runs follow the caller's choice), else
 * the first. An unknown name throws rather than quietly falling back to another app, which
 * would start, probe or stop the wrong one.
 */
export function selectApp(name = process.env.EFN_APP, apps = APPS) {
  if (!name) return apps[0];
  const app = apps.find((a) => a.name === name);
  if (!app) throw new Error(`Unknown app ${JSON.stringify(name)}; known: ${apps.map((a) => a.name).join(", ")}.`);
  return app;
}

/** The value of `--app <name>` in an argument list, or undefined. */
export function appArg(argv) {
  const at = argv.indexOf("--app");
  return at >= 0 ? argv[at + 1] : undefined;
}

/** Every entry of `list` that is not a usable regular expression, as a problem message. */
function regexProblems(list, where, flags = "") {
  if (list === undefined || list === null) return [];
  if (!Array.isArray(list)) return [`${where} must be an array of regular expressions`];
  const problems = [];
  for (const p of list) {
    try {
      new RegExp(p, flags);
    } catch (err) {
      problems.push(`${where}: invalid regular expression ${JSON.stringify(p)} (${err.message})`);
    }
  }
  return problems;
}

/**
 * Everything wrong with a merged config, one message per problem.
 *
 * Parsing alone lets through a value nothing notices, such as a check that can never match.
 */
export function validateConfig(cfg) {
  const problems = [];
  if (!Array.isArray(cfg.apps) || cfg.apps.length === 0) {
    problems.push("apps must be a non-empty array of { name, backend, web }");
  } else {
    const names = new Set();
    for (const app of cfg.apps) {
      if (!["name", "backend", "web"].every((k) => typeof app?.[k] === "string" && app[k].length > 0)) {
        problems.push(`apps: every entry needs string name, backend and web (got ${JSON.stringify(app)})`);
      } else if (names.has(app.name)) {
        problems.push(`apps: duplicate name ${JSON.stringify(app.name)}`);
      } else names.add(app.name);
    }
  }
  const account = cfg.project?.githubAccount;
  if (account !== null && account !== undefined && (typeof account !== "string" || !GITHUB_LOGIN.test(account))) {
    problems.push(`project.githubAccount must be a GitHub login or null (got ${JSON.stringify(account)})`);
  }
  for (const [i, c] of (cfg.verify?.checks ?? []).entries()) {
    problems.push(...regexProblems(c?.when, `verify.checks[${i}]${c?.name ? ` (${c.name})` : ""}.when`));
  }
  const accepted = cfg.audit?.accepted;
  if (!Array.isArray(accepted)) {
    problems.push(`audit.accepted must be an array of { id, reason, expires } (got ${JSON.stringify(accepted)})`);
  }
  const advisories = new Set();
  for (const [i, entry] of (Array.isArray(accepted) ? accepted : []).entries()) {
    const where = `audit.accepted[${i}]`;
    if (typeof entry?.id !== "string" || !/^GHSA(-[a-z0-9]{4}){3}$/.test(entry.id)) {
      problems.push(`${where}.id must be a GitHub advisory id, GHSA-xxxx-xxxx-xxxx (got ${JSON.stringify(entry?.id)})`);
    } else if (advisories.has(entry.id)) problems.push(`${where}: ${entry.id} is listed twice`);
    else advisories.add(entry.id);
    if (typeof entry?.reason !== "string" || !entry.reason.trim()) problems.push(`${where}.reason is required`);
    if (!isDate(entry?.expires)) problems.push(`${where}.expires must be a date, YYYY-MM-DD (got ${JSON.stringify(entry?.expires)})`);
  }
  if (!Array.isArray(cfg.tests?.roots)) problems.push("tests.roots must be an array");
  problems.push(...regexProblems([cfg.tests?.pattern], "tests.pattern"));
  return problems;
}

/**
 * Refuse to run on an invalid config. Called by the entry points, not on import; the unit suite holds
 * the committed config valid.
 */
export function assertValidConfig(cfg = config) {
  const problems = validateConfig(cfg);
  if (problems.length === 0) return;
  console.error(`agentic.config.json is invalid:\n${problems.map((p) => `  - ${p}`).join("\n")}`);
  process.exit(1);
}

/**
 * A positive integer from an environment variable or flag, else the fallback. A value that
 * is set but is not one stops the run: a value such as `abc` read as NaN, and every
 * comparison with NaN is false, so the limit it named silently stopped existing.
 */
export function positiveInt(raw, fallback, label = "value") {
  if (raw === undefined || raw === null || String(raw).trim() === "") return fallback;
  const n = Number(raw);
  if (Number.isInteger(n) && n > 0) return n;
  console.error(`${label} must be a positive integer (got ${JSON.stringify(raw)}).`);
  process.exit(1);
}

/** Compile an array of regular-expression strings, skipping anything unusable. */
export function compileRules(patterns, label = "rule") {
  return (patterns ?? [])
    .map((p) => {
      if (p instanceof RegExp) return p;
      try {
        return new RegExp(p);
      } catch (err) {
        console.error(`Ignoring an invalid ${label} in agentic.config.json: ${p} (${err.message})`);
        return null;
      }
    })
    .filter(Boolean);
}

/** Split a configured command string into something `spawnSync` can run. */
export { commandParts } from "./proc.mjs";

/** Substitute `{{name}}` placeholders — used for `{{api}}` in live-check commands. */
export function fill(template, values) {
  return String(template ?? "").replace(/\{\{(\w+)\}\}/g, (whole, key) =>
    Object.prototype.hasOwnProperty.call(values ?? {}, key) ? String(values[key]) : whole,
  );
}

function git(...args) {
  const r = spawnSync("git", args, { cwd: REPO_ROOT, encoding: "utf8", windowsHide: true });
  return r.status === 0 ? r.stdout.trim() : "";
}

/**
 * Where pull requests go: the configured branch, else whatever `origin/HEAD` points at,
 * else `main` or `master` — whichever of them exists.
 */
export function resolveBaseBranch(configured, { originHead = "", existing = [] } = {}) {
  if (configured) return configured;
  const head = originHead.replace(/^refs\/remotes\/origin\//, "").replace(/^origin\//, "");
  if (head) return head;
  return existing.find((b) => b === "main" || b === "master") ?? "main";
}

/** The branch pull requests target and "shipped" is measured against. */
export const BASE_BRANCH = resolveBaseBranch(config.project.baseBranch, {
  originHead: git("symbolic-ref", "--quiet", "refs/remotes/origin/HEAD"),
  existing: git("branch", "--list", "main", "master", "--format=%(refname:short)")
    .split("\n")
    .map((b) => b.trim())
    .filter(Boolean),
});

/** The shared default GitHub login (`project.githubAccount`), or null; `git config agentic.githubAccount` wins over it (`lib/gh-account.mjs`). */
export const GITHUB_ACCOUNT = config.project.githubAccount ?? null;
