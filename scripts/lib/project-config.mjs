/**
 * The one file that knows anything about *this* repository.
 *
 * Everything else in `scripts/` is the tooling: it gates and verifies a change, says which
 * agents and skills a diff owes, and runs the app. None of that should have to know what the
 * project builds. The project-specific half —
 * which paths belong to which specialist, what the gate command is, which checks a change
 * demands, how the app is started for a live check — lives in `agentic.config.json` at the
 * repository root, and is read here.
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
 * Where the config is read from. `AGENTIC_CONFIG` overrides it — used by the hook tests,
 * which need a fixture config rather than the host project's own.
 */
export const CONFIG_PATH = process.env.AGENTIC_CONFIG
  ? resolve(process.env.AGENTIC_CONFIG)
  : join(REPO_ROOT, "agentic.config.json");

/**
 * What the framework assumes when the config says nothing.
 *
 * Deliberately thin: a gate command, two universal reviewers, and no live checks. A default
 * that invented a service to start or a test root that does not exist would fail on the
 * first run in a way that looks like a bug in the framework rather than a missing setting.
 */
const DEFAULTS = {
  project: {
    name: "this repository",
    /** The branch work happens on. `null` means whatever branch is checked out. */
    branch: null,
    /** Where pull requests go. `null` means `origin/HEAD`, else `main` or `master`. */
    baseBranch: null,
    /**
     * `solo`: one developer, building on whatever branch is checked out — the base branch
     * included. `team`: several developers share the base branch, so nothing is built on it;
     * each spec is built on a branch of its own and reaches the base through a pull request.
     */
    workflow: "solo",
    /**
     * A GitHub login `gh` acts as in every clone, whatever account `gh auth switch` made active
     * globally — exported as GH_TOKEN by the SessionStart hook and by `.envrc`
     * (`lib/gh-account.mjs`). Each developer's own `git config agentic.githubAccount` wins over
     * it, so it is only a shared default (a team bot account, say). `null` leaves `gh` on each
     * developer's chosen or global account.
     */
    githubAccount: null,
    /** The traps a typecheck misses, which every change must respect. */
    conventions: [],
  },
  commands: {
    gate: "pnpm gate",
    verify: "pnpm verify",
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
  /**
   * Which agent owns which paths. `match` entries are regular expressions as strings,
   * anchored however you like, tested against repository-relative paths.
   */
  departments: [
    {
      agent: "qa-engineer",
      label: "QA / acceptance",
      always: true,
      phase: "review",
      order: 1,
      why: "Asks whether the brief was actually satisfied, not merely whether the build is green.",
    },
    {
      agent: "code-reviewer",
      label: "Code review",
      always: true,
      phase: "review",
      order: 2,
      why: "Sees what a green gate cannot: a check weakened to pass, a guard quietly removed.",
    },
  ],
  /** Procedures a change owes, keyed on the diff's paths. */
  skills: [],
  /** Paths that belong to no department: generated records. */
  unownedPaths: ["^\\.agent-runs/", "^docs/builds/"],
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
  hooks: {
    /** Extra shell patterns the Bash guard refuses, as regular expression strings. */
    deniedCommands: [],
    /** Lets an agent run a local `git merge` (in `team`, not on the base branch). Pull requests stay the owner's. */
    allowLocalMerge: false,
    /** Lets an agent run `git branch -D` on branches it names, never a protected one. */
    allowBranchForceDelete: false,
    /** Extra paths no agent may write to: regular expressions, or `{ pattern, message }`. */
    protectedPaths: [],
    /**
     * MCP tools no agent may call, by server: `{ "redis": ["set", "delete"] }`. `pnpm agents:sync`
     * writes them into Claude's `permissions.deny`, Codex's `disabled_tools` and OpenCode's rules.
     */
    deniedMcpTools: {},
    /**
     * Conventions a typecheck cannot catch, reported after every edit.
     * `{ paths: [regex], forbid: regex, message: string }`
     */
    conventions: [],
  },
  /** What the other agent harnesses need configured for this project. */
  harnesses: {
    /**
     * The harnesses besides Claude Code this project uses: any of `codex` and `opencode`. Claude
     * Code is always on, since `.claude/` is the source the others are copied from; `pnpm agents:sync`
     * writes only the enabled harnesses' copies.
     */
    enabled: [],
    codex: {
      /**
       * Codex reads at most this many bytes of the AGENTS.md files it combines (the root's down to
       * the directory it starts in) and silently drops the rest: its own default is 32 KiB.
       */
      projectDocMaxBytes: 131072,
    },
  },
};

function isPlainObject(value) {
  return value !== null && typeof value === "object" && !Array.isArray(value);
}

/**
 * Arrays replace rather than concatenate.
 *
 * A project that lists three departments means those three, not those three plus whatever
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
    // A malformed config is worth stopping for: every downstream decision — which agents a
    // change owes, what verification it needs — would otherwise silently fall back to the
    // defaults, and a run that verified less than it should have is the failure mode this
    // whole package exists to prevent.
    //
    // Exit 2, not 1. The guards in .claude/hooks import this module, and Claude Code reads a
    // hook's exit 1 as "the hook broke, carry on" but exit 2 as a refusal — so with 1, one
    // stray comma here switched every guard off. With 2 they fail closed until it is fixed.
    // To every script caller, 2 is simply a failure.
    console.error(
      `agentic.config.json could not be parsed: ${err.message}\n` +
        "Every guard refuses until it parses again — fix the file by hand.",
    );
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

/** The harnesses besides Claude Code a project may enable (`harnesses.enabled`). */
export const HARNESSES = ["codex", "opencode"];

/** The ways a project may share its base branch — see `project.workflow` in DEFAULTS. */
export const WORKFLOWS = ["solo", "team"];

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
 * Parsing alone let through the values that do the most damage precisely because nothing
 * notices them: an invalid department regex was logged once and dropped, silently removing
 * that reviewer's requirement from every change. It is now a refusal.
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
  if (!WORKFLOWS.includes(cfg.project?.workflow)) {
    problems.push(`project.workflow must be ${WORKFLOWS.join(" or ")} (got ${JSON.stringify(cfg.project?.workflow)})`);
  }
  const account = cfg.project?.githubAccount;
  if (account !== null && account !== undefined && (typeof account !== "string" || !GITHUB_LOGIN.test(account))) {
    problems.push(`project.githubAccount must be a GitHub login or null (got ${JSON.stringify(account)})`);
  }
  for (const key of ["gate", "verify"]) {
    if (typeof cfg.commands?.[key] !== "string" || !cfg.commands[key].trim()) {
      problems.push(`commands.${key} must be a command`);
    }
  }

  if (!Array.isArray(cfg.departments)) problems.push("departments must be an array");
  const agents = new Set();
  for (const [i, d] of (Array.isArray(cfg.departments) ? cfg.departments : []).entries()) {
    const where = `departments[${i}]${d?.agent ? ` (${d.agent})` : ""}`;
    // An agent may appear once per phase — a designer that briefs first and reviews after is
    // two entries by design — but twice in one phase is a copy-paste that shadows itself.
    const key = `${d?.agent}\0${d?.phase ?? "review"}`;
    if (typeof d?.agent !== "string" || !d.agent) problems.push(`${where}.agent is required`);
    else if (agents.has(key)) problems.push(`${where}: ${d.agent} is listed twice in the ${d.phase ?? "review"} phase`);
    else agents.add(key);
    if (!d?.always && !Array.isArray(d?.match)) problems.push(`${where} needs \`match\` paths or \`always: true\``);
    problems.push(...regexProblems(d?.match, `${where}.match`));
    problems.push(...regexProblems(d?.exceptWhenOnly, `${where}.exceptWhenOnly`));
    if (d?.exceptWhenOnly !== undefined && !d?.always) {
      problems.push(`${where}.exceptWhenOnly only applies to an \`always: true\` department`);
    }
    if (d?.phase !== undefined && !["design", "build", "review"].includes(d.phase)) {
      problems.push(`${where}.phase must be design, build or review (got ${JSON.stringify(d.phase)})`);
    }
    // A browser check judges a built page, so only a reviewer can owe one.
    if (d?.browser !== undefined && (d.browser !== "required" || (d.phase ?? "review") !== "review")) {
      problems.push(`${where}.browser must be "required", on a review department (got ${JSON.stringify(d.browser)})`);
    }
  }

  for (const [i, sk] of (Array.isArray(cfg.skills) ? cfg.skills : []).entries()) {
    const where = `skills[${i}]${sk?.skill ? ` (${sk.skill})` : ""}`;
    if (typeof sk?.skill !== "string" || !sk.skill) problems.push(`${where}.skill is required`);
    // A skill is owed only by the paths it matches: an entry without any is never owed.
    if (!Array.isArray(sk?.match) || sk.match.length === 0) problems.push(`${where} needs \`match\` paths`);
    problems.push(...regexProblems(sk?.match, `${where}.match`));
  }

  problems.push(...regexProblems(cfg.unownedPaths, "unownedPaths"));
  for (const [i, c] of (cfg.verify?.checks ?? []).entries()) {
    problems.push(...regexProblems(c?.when, `verify.checks[${i}]${c?.name ? ` (${c.name})` : ""}.when`));
  }
  if (cfg.hooks?.protectedPaths !== undefined && cfg.hooks?.protectedPaths !== null && !Array.isArray(cfg.hooks.protectedPaths)) {
    problems.push("hooks.protectedPaths must be an array of regular expressions or { pattern, message }");
  }
  for (const [i, entry] of (Array.isArray(cfg.hooks?.protectedPaths) ? cfg.hooks.protectedPaths : []).entries()) {
    const pattern = typeof entry === "string" ? entry : entry?.pattern;
    if (typeof pattern !== "string") problems.push(`hooks.protectedPaths[${i}] must be a regular expression or { pattern, message }`);
    else problems.push(...regexProblems([pattern], `hooks.protectedPaths[${i}]`));
  }
  for (const [i, rule] of (cfg.hooks?.deniedCommands ?? []).entries()) {
    const pattern = typeof rule === "string" ? rule : rule?.pattern;
    const flags = typeof rule === "object" ? (rule?.flags ?? "") : "";
    problems.push(...regexProblems([pattern], `hooks.deniedCommands[${i}]`, flags));
  }
  for (const [i, rule] of (cfg.hooks?.conventions ?? []).entries()) {
    problems.push(...regexProblems(rule?.paths, `hooks.conventions[${i}].paths`));
    problems.push(...regexProblems(rule?.except, `hooks.conventions[${i}].except`));
    problems.push(...regexProblems([rule?.forbid], `hooks.conventions[${i}].forbid`, rule?.flags ?? "g"));
  }
  for (const key of ["allowLocalMerge", "allowBranchForceDelete"]) {
    const value = cfg.hooks?.[key];
    if (value !== undefined && typeof value !== "boolean") problems.push(`hooks.${key} must be true or false (got ${JSON.stringify(value)})`);
  }
  const deniedMcp = cfg.hooks?.deniedMcpTools;
  if (deniedMcp !== undefined && deniedMcp !== null) {
    if (typeof deniedMcp !== "object" || Array.isArray(deniedMcp)) {
      problems.push("hooks.deniedMcpTools must be an object of server name → tool names");
    } else {
      for (const [server, tools] of Object.entries(deniedMcp)) {
        if (!/^[A-Za-z0-9-]+$/.test(server)) problems.push(`hooks.deniedMcpTools: server name ${JSON.stringify(server)} must be letters, digits and hyphens`);
        if (!Array.isArray(tools) || tools.some((t) => typeof t !== "string" || !/^\w+$/.test(t))) {
          problems.push(`hooks.deniedMcpTools.${server} must be an array of tool names (letters, digits and underscores)`);
        }
      }
    }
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
  const enabled = cfg.harnesses?.enabled;
  if (!Array.isArray(enabled)) {
    problems.push(`harnesses.enabled must be an array of ${HARNESSES.join(" and ")} (got ${JSON.stringify(enabled)})`);
  } else {
    for (const name of enabled) {
      if (name === "claude") problems.push("harnesses.enabled: Claude Code is always on; list only the other harnesses");
      else if (!HARNESSES.includes(name)) problems.push(`harnesses.enabled: unknown harness ${JSON.stringify(name)} (known: ${HARNESSES.join(", ")})`);
    }
    const repeated = enabled.filter((n, i) => enabled.indexOf(n) !== i);
    if (repeated.length > 0) problems.push(`harnesses.enabled lists ${[...new Set(repeated)].join(", ")} more than once`);
  }
  const docMax = cfg.harnesses?.codex?.projectDocMaxBytes;
  if (!Number.isInteger(docMax) || docMax <= 0) {
    problems.push(`harnesses.codex.projectDocMaxBytes must be a positive integer (got ${JSON.stringify(docMax)})`);
  }
  if (!Array.isArray(cfg.tests?.roots)) problems.push("tests.roots must be an array");
  problems.push(...regexProblems([cfg.tests?.pattern], "tests.pattern"));
  return problems;
}

/**
 * Refuse to run on an invalid config. Called by the engine's entry points — not on import,
 * because the hooks import this module too, and a hook that exits on a config typo stops
 * guarding rather than stopping the session. The unit suite holds the committed config valid.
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
 * The branch a configured value names, or the one checked out when it names none. Pure
 * apart from the `current` fallback, so the resolution rule is testable without a repo.
 */
export function resolveWorkBranch(configured, current) {
  return configured || current || "main";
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

/** The branch work happens on. Everything refuses to build anywhere else. */
export const WORK_BRANCH = resolveWorkBranch(
  config.project.branch,
  git("rev-parse", "--abbrev-ref", "HEAD"),
);

/** The branch pull requests target and "shipped" is measured against. */
export const BASE_BRANCH = resolveBaseBranch(config.project.baseBranch, {
  originHead: git("symbolic-ref", "--quiet", "refs/remotes/origin/HEAD"),
  existing: git("branch", "--list", "main", "master", "--format=%(refname:short)")
    .split("\n")
    .map((b) => b.trim())
    .filter(Boolean),
});

/**
 * The branches nothing here pushes to: the base branch, `project.branch` when one is named,
 * and the usual shared names (`main`, `master`, `develop`). One list, so the shell guard and the session
 * banner cannot disagree about which branch is safe — they did, over `develop`.
 */
export const PROTECTED_BRANCHES = Object.freeze(
  [...new Set([BASE_BRANCH, config.project.branch, "main", "master", "develop"].filter(Boolean))],
);

/** The project's own name, for the session banner. */
export const PROJECT_NAME = config.project.name || "this repository";

/** The shared default GitHub login (`project.githubAccount`), or null; `git config agentic.githubAccount` wins over it (`lib/gh-account.mjs`). */
export const GITHUB_ACCOUNT = config.project.githubAccount ?? null;

/** `solo` or `team` — how this project shares its base branch (`project.workflow`). */
export const WORKFLOW = config.project.workflow;

/**
 * The harnesses besides Claude Code this project enables (`harnesses.enabled`), known names only, in
 * `HARNESSES` order. Read defensively, like `CODEX_DOC_MAX_BYTES`: a key hand-edited to anything but an
 * array reads as none enabled rather than throwing. `validateConfig` reports it.
 */
export const ENABLED_HARNESSES = enabledHarnesses(config);

/** `harnesses.enabled` of a config, known names only, in `HARNESSES` order. */
export function enabledHarnesses(cfg) {
  const enabled = cfg?.harnesses?.enabled;
  return Array.isArray(enabled) ? HARNESSES.filter((h) => enabled.includes(h)) : [];
}

/**
 * The bytes of combined AGENTS.md Codex is configured to read (`harnesses.codex.projectDocMaxBytes`).
 * Read defensively: the guards import this module, and a `harnesses` key hand-edited to null must
 * not throw here, because a guard that crashes lets the call through. `validateConfig` reports it.
 */
export const CODEX_DOC_MAX_BYTES = config.harnesses?.codex?.projectDocMaxBytes ?? DEFAULTS.harnesses.codex.projectDocMaxBytes;

/**
 * Why work may not be built on `branch`, or null when it may.
 *
 * In a team the base branch is shared: a spec built there by one developer is
 * built again by the next, and a task committed there reaches everyone unreviewed.
 * So team mode refuses it outright and the developer works on a branch of their own. Solo
 * mode builds wherever it is, the base branch included. Pure, so the rule is testable.
 */
export function workflowRefusal({ workflow = WORKFLOW, branch, base = BASE_BRANCH } = {}) {
  if (workflow !== "team" || !branch || branch !== base) return null;
  return (
    `project.workflow is "team", and this checkout is on ${base}, the branch everyone shares.\n` +
    "Plan and build on a branch of your own, then open a pull request:\n\n" +
    "  git switch -c feat/<name>"
  );
}
