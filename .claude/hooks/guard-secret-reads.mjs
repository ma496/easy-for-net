#!/usr/bin/env node
/**
 * PreToolUse guard: refuse reading a file that holds live credentials, through Read or Grep.
 *
 * The shell guard stops `cat .env`; `settings.json` denies the Read tool on `./.env` alone.
 * That left the Read tool free to open `.env.production` or a per-environment
 * `appsettings.*.json` — the very files the shell guard calls live credentials — and a
 * session with permissions bypassed would do it without asking. Permission `deny`
 * rules cannot carve out the shared `.env.example`, so the rule lives here, where it runs in
 * every permission mode.
 *
 * Every path a call names is checked, whatever the tool. A search (Claude Code's Grep,
 * OpenCode's grep) is also refused when its file filter (`glob`, `include`) aims at the secret
 * files — `.env*`, `?env`, `appsettings.*.json` — rather than at files in general: ripgrep skips
 * git-ignored files, but nothing promises every harness's search does, or that every checkout
 * ignores them, and a filter naming the secrets says what the search is for. A broad filter
 * (`*.json`) or none is left alone. Listing names (Glob) reveals nothing and is not guarded.
 *
 * The call arrives in Claude Code's, Codex's or OpenCode's shape (lib/harness-input.mjs).
 * Exit 2 blocks the call and returns stderr to the model. Exit 0 allows it.
 */
import { normalizeToolCall, readStdin } from "./lib/harness-input.mjs";
import { secretRuleFor } from "./secret-paths.mjs";

/** Names the secret rules cover, for testing a filter against. Every one is refused by `secretRuleFor`. */
const SECRET_SAMPLES = [
  ".env",
  ".env.local",
  ".env.development",
  ".env.production",
  ".env.test",
  "appsettings.Development.json",
  "appsettings.Testing.json",
  "appsettings.Production.json",
  "appsettings.Staging.json",
];
/** Ordinary names: a filter matching one of these is a broad search, judged like no filter at all. */
const ORDINARY_SAMPLES = ["app.ts", "page.tsx", "Program.cs", "package.json", "README.md", "notes.txt", "a.yml"];
const DIRS = ["", "src/", "src/backend/Source/"];
/** More alternatives than any real filter has: past this a filter is refused rather than expanded. */
const MAX_ALTERNATIVES = 256;

/**
 * The secret rule a search filter aims at, or null.
 *
 * The filter is matched, the way ripgrep reads a glob, against the secret file names above and
 * against ordinary ones. It aims at the secrets when it matches one of them and none of the
 * ordinary names: `.env*`, `?env`, `appsettings.D*`, `*.Development.json`. One that matches
 * ordinary files too (`*`, `*.json`) is a broad search, left alone like a search with no filter.
 * A `!`-negated filter excludes files and is never refused.
 */
export function secretRuleForGlob(glob) {
  const g = String(glob ?? "").trim();
  if (!g || g.startsWith("!")) return null;
  const alternatives = expandBraces(g);
  if (alternatives === null) return SECRETS_FILTER_TOO_LARGE;
  for (const alt of alternatives) {
    const re = globToRegExp(alt);
    if (!re) continue;
    const matches = (name) => DIRS.some((dir) => re.test(dir + name));
    if (ORDINARY_SAMPLES.some(matches)) continue;
    const hit = SECRET_SAMPLES.find(matches);
    if (hit) return secretRuleFor(hit);
  }
  return null;
}

const SECRETS_FILTER_TOO_LARGE = {
  what: "has too many alternatives to check against the secret files",
  instead: "Name the files to search more simply.",
};

/** `{a,b}` alternatives spelled out (`*.{env,ts}` → `*.env`, `*.ts`), or null past MAX_ALTERNATIVES. */
function expandBraces(glob) {
  let done = [];
  let pending = [glob];
  while (pending.length > 0) {
    const next = [];
    for (const g of pending) {
      const m = g.match(/\{([^{}]*)\}/);
      if (!m) {
        done.push(g);
        continue;
      }
      for (const alt of m[1].split(",")) next.push(g.slice(0, m.index) + alt + g.slice(m.index + m[0].length));
    }
    // Counted before anything is expanded further, so a hostile filter costs no more than this.
    if (done.length + next.length > MAX_ALTERNATIVES) return null;
    pending = next;
  }
  return done;
}

/**
 * A glob as a regular expression over a forward-slash path. A filter with no `/` matches a file's
 * name at any depth, as in ripgrep; a wildcard matches a leading dot too, as ripgrep's does.
 */
function globToRegExp(glob) {
  let src = "";
  for (let i = 0; i < glob.length; i++) {
    const c = glob[i];
    if (c === "*") {
      if (glob[i + 1] === "*") {
        src += ".*";
        i++;
        if (glob[i + 1] === "/") i++;
      } else src += "[^/]*";
    } else if (c === "?") src += "[^/]";
    else if (c === "[") {
      const end = glob.indexOf("]", i + 2);
      if (end === -1) src += "\\[";
      else {
        const body = glob.slice(i + 1, end).replace(/^!/, "^").replace(/\\/g, "\\\\");
        src += `[${body}]`;
        i = end;
      }
    } else src += c.replace(/[.+^$()|\\{}\]]/g, "\\$&");
  }
  const anchored = glob.includes("/") ? `^/?${src.replace(/^\//, "")}$` : `(^|/)${src}$`;
  try {
    return new RegExp(anchored, "i");
  } catch {
    return null;
  }
}

const call = normalizeToolCall(await readStdin());
if (call) {
  const tool = call.tool || "this tool";
  for (const target of call.paths) {
    const rule = secretRuleFor(target);
    if (rule) {
      process.stderr.write(`Blocked: ${tool} would read '${target}', which ${rule.what}. ${rule.instead}\n`);
      process.exit(2);
    }
  }
  const rule = call.kind === "search" ? secretRuleForGlob(call.glob) : null;
  if (rule) {
    process.stderr.write(`Blocked: ${tool} would search files matching '${call.glob}', which ${rule.what}. ${rule.instead}\n`);
    process.exit(2);
  }
}
process.exit(0);
