#!/usr/bin/env node
/**
 * PreToolUse guard for the shell tools — Bash and PowerShell alike.
 *
 * settings.json `deny` matches literal command shapes; this catches the variants and
 * compound commands (`a && b`, `sh -c "..."`) that slip past a prefix match. Both shells
 * reach the same files and the same git, so one set of rules covers both: paths may use
 * either slash, and the PowerShell spellings of the read and search commands count too.
 *
 * Heredoc bodies and PowerShell here-strings are stripped before matching: writing a file
 * that *documents* a destructive command is not running one. Search patterns are blanked
 * for the same reason — `grep -rn 'git merge' .claude/` looks for the word, it does not
 * merge.
 *
 * Exit 2 blocks the call and returns stderr to the model. Exit 0 allows it.
 *
 * Every rule here is covered by hook-tests.mjs, which `pnpm gate` runs. A rule without
 * a test is a rule that will be silently broken by the next edit.
 */
import { execSync } from "node:child_process";
import { existsSync } from "node:fs";
import { BASE_BRANCH, config, PROTECTED_BRANCHES as SHARED_PROTECTED } from "../../scripts/lib/project-config.mjs";
import { normalizeToolCall, readStdin } from "./lib/harness-input.mjs";
import { branchesReached, dropComments, UNKNOWN } from "./lib/moved-branches.mjs";
import { SHORT_NAME } from "./secret-paths.mjs";

// Claude Code, Codex and OpenCode each describe the call their own way (lib/harness-input.mjs).
// Every call's `command` is judged here; a Codex patch carries none and is the path guard's.
const call = normalizeToolCall(await readStdin());
if (!call) process.exit(0);
const command = call.command;
const tool = call.tool;
if (!command.trim()) process.exit(0);

/**
 * Remove heredoc bodies. `cat > f <<'EOF' ... EOF` writes data; the data is not a command
 * and must not be scanned for destructive patterns, or every doc mentioning them is blocked.
 */
function stripHeredocs(input) {
  const lines = input.split("\n");
  const out = [];
  let delimiter = null;
  let allowIndent = false;

  for (const line of lines) {
    if (delimiter !== null) {
      const candidate = allowIndent ? line.trim() : line;
      if (candidate === delimiter) delimiter = null;
      continue; // drop body and terminator
    }
    const match = line.match(/<<(-?)\s*(["']?)([A-Za-z_][A-Za-z0-9_]*)\2/);
    if (match) {
      allowIndent = match[1] === "-";
      delimiter = match[3];
    }
    out.push(line);
  }
  return out.join("\n");
}

// Commands that only ever *read* text. Their search pattern is data, never something the
// shell runs, so the pattern must not be matched against the rules below.
const SEARCH_TOOLS = new Set(["grep", "egrep", "fgrep", "rg", "ag", "ack", "select-string", "sls", "findstr"]);

// Commands that can safely stand downstream of a search in a pipeline: they reshape or
// display text and cannot execute it. Anything else — psql, sh, xargs — can, so a search
// feeding one of those keeps its pattern in the scan.
const TEXT_FILTERS = new Set([
  "head", "tail", "wc", "sort", "uniq", "cut", "nl", "column", "less", "more", "cat", "tr",
  "select-object", "select", "sort-object", "measure-object", "format-table", "format-list",
  "out-string", "out-host",
]);

/**
 * Split `text` into pieces at the top-level occurrences of any separator `isSep` accepts,
 * ignoring separators inside quotes. Returns absolute {start, end} spans.
 */
function splitTopLevel(text, isSep) {
  const spans = [];
  let start = 0;
  let quote = null;

  for (let i = 0; i < text.length; i++) {
    const ch = text[i];
    if (quote) {
      if (ch === "\\" && quote === '"') i++;
      else if (ch === quote) quote = null;
      continue;
    }
    if (ch === "'" || ch === '"') {
      quote = ch;
      continue;
    }
    if (ch === "\\") {
      i++;
      continue;
    }
    const width = isSep(text, i);
    if (width > 0) {
      spans.push({ start, end: i });
      i += width - 1;
      start = i + 1;
    }
  }
  spans.push({ start, end: text.length });
  return spans;
}

/** Tokenise one simple command, recording where each word sits and whether it was quoted. */
function tokenise(text, offset) {
  const tokens = [];
  let i = 0;

  while (i < text.length) {
    while (i < text.length && /\s/.test(text[i])) i++;
    if (i >= text.length) break;

    const start = i;
    let value = "";
    let quoted = false;

    while (i < text.length && !/\s/.test(text[i])) {
      const ch = text[i];
      if (ch === "'" || ch === '"') {
        quoted = true;
        i++;
        while (i < text.length && text[i] !== ch) {
          if (ch === '"' && text[i] === "\\") i++;
          value += text[i];
          i++;
        }
        i++; // past the closing quote
        continue;
      }
      if (ch === "\\") {
        i++;
        value += text[i] ?? "";
        i++;
        continue;
      }
      value += ch;
      i++;
    }
    tokens.push({ value, quoted, start: offset + start, end: offset + i });
  }
  return tokens;
}

/** The executable a simple command runs, with any leading VAR=value assignments skipped. */
function commandHead(tokens) {
  const word = tokens.find((t) => t.quoted || !/^[A-Za-z_][A-Za-z0-9_]*=/.test(t.value));
  return word ? word.value.replace(/^.*[\\/]/, "").replace(/\.exe$/i, "").toLowerCase() : "";
}

/**
 * Blank the search pattern handed to grep and friends.
 *
 * Every rule below matches the command as text, so `grep -rn 'git merge' .claude/` reads
 * as a merge and gets refused — but searching for the name of a dangerous command is not
 * running one, the same principle that already drops heredoc bodies.
 *
 * Only the pattern is blanked, never the flags or paths: `grep KEY '.env'` still trips the
 * secrets rule. And only when nothing downstream could execute what the search prints, so
 * `grep DROP dump.sql | psql` keeps its text and stays blocked.
 */
const isPipe = (t, i) => (t[i] === "|" && t[i + 1] !== "|" && t[i - 1] !== "|" ? 1 : 0);
const isBreak = (t, i) => {
  if (t[i] === "\n" || t[i] === ";") return 1;
  if ((t[i] === "&" || t[i] === "|") && t[i + 1] === t[i]) return 2;
  if (t[i] === "&") return 1;
  return 0;
};

function blankSearchPatterns(input) {
  const blanks = [];

  for (const piece of splitTopLevel(input, isBreak)) {
    const pieceText = input.slice(piece.start, piece.end);
    const stages = splitTopLevel(pieceText, isPipe).map((s) => {
      const offset = piece.start + s.start;
      return { tokens: tokenise(pieceText.slice(s.start, s.end), offset) };
    });

    stages.forEach((stage, index) => {
      // Text a later stage could run is never blanked: `git commit -m "…" | sh` prints the
      // message on its summary line, and `grep 'DROP …' f | psql` hands the pattern on.
      const downstreamExecutes = stages
        .slice(index + 1)
        .some((later) => !TEXT_FILTERS.has(commandHead(later.tokens)));
      if (downstreamExecutes) return;

      // A commit or tag message is prose about the change, and prose names commands:
      // "never git merge here" was refused as a merge. Its quoted value is blanked like a
      // search pattern — the rest of the command, every flag and path, is still scanned.
      // Not under PowerShell, whose strings do not end where this tokeniser's do: `\"` is
      // an escaped quote to bash and a backslash then a closing quote to PowerShell, so a
      // message could hide a command PowerShell then runs.
      if (commandHead(stage.tokens) === "git") {
        if (/powershell/i.test(tool)) return;
        const args = stage.tokens.slice(1);
        // Past git's global options, the same ones stripGitGlobals sees through.
        let at = 0;
        while (at < args.length && args[at].value.startsWith("-")) {
          at += /^(-C|-c|--git-dir|--work-tree|--namespace|--exec-path|--config-env)$/.test(args[at].value) ? 2 : 1;
        }
        const verb = args[at];
        if (verb && /^(commit|tag)$/.test(verb.value)) {
          stage.tokens.forEach((t, i) => {
            const next = stage.tokens[i + 1];
            const takesMessage = /^-[a-zA-Z]*m$/.test(t.value) || t.value === "--message";
            const candidate = takesMessage ? next : /^(-m|--message=)./.test(t.value) && t.quoted ? t : null;
            if (!candidate?.quoted) return;
            // Bash runs nothing inside single quotes, so a message that is one such string is prose. Only
            // when its opening quote surely opens one: after a comment's apostrophe, a nested quote or a
            // heredoc this tokeniser may have it backwards, and in arithmetic (`$((…))`, `a[…]`) single
            // quotes quote nothing. Either way the `$(…)` in it would run.
            const raw = input.slice(candidate.start, candidate.end);
            const surelyProse = /^(?:-m|--message=)?'[^']*'$/.test(raw) && !/["'\\`#([{]|<</.test(input.slice(0, candidate.start));
            if (!surelyProse && /\$\(|`|\\"/.test(raw)) return;
            blanks.push(candidate);
          });
        }
        return;
      }
      if (!SEARCH_TOOLS.has(commandHead(stage.tokens))) return;

      // The pattern is the first argument that is not an option. `-e PATTERN` lands here
      // too, since the flag itself is skipped and its value is not.
      // PowerShell's Select-String names it instead: `-Pattern PATTERN`, wherever it sits.
      const args = stage.tokens.slice(1);
      const named = args.findIndex((t) => !t.quoted && /^-pattern$/i.test(t.value));
      const pattern = named >= 0 ? args[named + 1] : args.find((t) => t.quoted || !t.value.startsWith("-"));
      if (!pattern || !pattern.quoted) return;

      // `$(...)` and backticks run a command even inside quotes — never blank those.
      const raw = input.slice(pattern.start, pattern.end);
      if (/\$\(|`/.test(raw)) return;

      blanks.push(pattern);
    });
  }

  if (blanks.length === 0) return input;

  let out = "";
  let cursor = 0;
  for (const span of blanks.sort((a, b) => a.start - b.start)) {
    out += input.slice(cursor, span.start) + "''";
    cursor = span.end;
  }
  return out + input.slice(cursor);
}

/**
 * Remove PowerShell here-string bodies — `@'` / `@"` on the end of a line, closed by `'@` /
 * `"@` at the start of one. They are PowerShell's heredoc: data, not a command.
 */
function stripHereStrings(input) {
  const lines = input.split("\n");
  const out = [];
  let closer = null;
  for (const line of lines) {
    if (closer !== null) {
      if (line.startsWith(closer)) {
        closer = null;
        out.push(line.slice(2));
      }
      continue;
    }
    const open = line.match(/@(['"])\s*$/);
    if (open) closer = `${open[1]}@`;
    out.push(line);
  }
  return out.join("\n");
}

const scanned = blankSearchPatterns(stripHereStrings(stripHeredocs(command)));

/**
 * Every simple command in the line, separately: split at `;`, `&&`, `||`, `&`, newlines and
 * pipes. An exemption is judged per segment. Judged on the whole line, `ls . && cat .env`
 * was an "existence check" because it happened to start with `ls`.
 */
const segments = [];
for (const piece of splitTopLevel(scanned, isBreak)) {
  const text = scanned.slice(piece.start, piece.end);
  for (const stage of splitTopLevel(text, isPipe)) {
    const s = text.slice(stage.start, stage.end).trim();
    if (s) segments.push(s);
  }
}

// --- existence checks: what excuses a command that names a secret file -----------
// Asking whether a file exists reveals nothing in it. The excuse goes to a plain check only: it is
// refused for any shape not recognised below, because a shell has too many ways to open a file
// from inside, around or after an `ls` to list them all.

/** The line without the redirects that only quiet a command; the `&` of `2>&1` is no separator. */
const quieted = scanned.replace(/(?:\d?>>?|&>)\s*\/dev\/null(?=[\s;&|)]|$)|\d?>&\d(?=[\s;&|)]|$)/g, " ");
/** Each simple command of `quieted`, with the pipe stages after it and the text on either side. */
const secretSegments = splitTopLevel(quieted, isBreak).flatMap((piece) => {
  const text = quieted.slice(piece.start, piece.end);
  const stages = splitTopLevel(text, isPipe);
  return stages.map((stage, k) => ({
    text: text.slice(stage.start, stage.end).trim(),
    later: stages.slice(k + 1).map((next) => text.slice(next.start, next.end).trim()),
    before: quieted.slice(0, piece.start + stage.start),
    after: quieted.slice(piece.start + stage.end),
  }));
});

const EXISTENCE_CHECK = /^(ls|stat|test|\[|Test-Path)\s/i;
/** Substitutions that only build a path: the folder it starts from, a variable, PowerShell's Join-Path. */
const PATH_BUILDER = /\$\((?:pwd|git rev-parse --show-toplevel)\)|\$\{\w+\}|\(Join-Path\s([^(){}`|;&<>]*)\)/gi;
/** What may follow a check in a pipe: it filters the names. PowerShell's `cat` would open them. */
const NAME_FILTER = /^(head|tail|wc|sort|uniq|cut|nl|column|tr|grep|egrep|fgrep)(\s|$)/;
/** Whether a filter could run a command, or open the names it is given (`sort --files0-from`, quoted or not). */
const filterOpens = (stage) => /[(){}`<>\n]/.test(stage) || /\s--f/.test(stage.replace(/["'\\]/g, ""));
const GROUP_OPENS = /[({`]|\b(if|for|while|until|case|select)\b/;
const GROUP_CLOSES = /[)}`]|\b(fi|done|esac)\b/;

/** Whether a segment only asks if the files it names exist. `isSecret` finds a secret file in a text. */
function onlyChecksExistence({ text, later, before, after }, isSecret) {
  if (!EXISTENCE_CHECK.test(text)) return false;
  // Where the command ends is unsure: a newline inside it, or a backslash before a quote or a
  // separator, which bash reads as an escape and PowerShell as the end of a path (`ls C:\repo\; …`).
  if (/\n|\\["';&|]/.test(text)) return false;
  // Nothing in it runs another command. A bracket in plain quotes (`'%a (%U)'`) is only text.
  const bare = text.replace(PATH_BUILDER, " $1 ").replace(/'[^']*'|"[^"]*"/g, (q) => (/^"[^]*[$`]/.test(q) ? q : " "));
  if (/[(){}`]/.test(bare)) return false;
  // It neither writes over the file nor reads from it, and no redirect was cut in two (`2>&-`).
  if (/[<>]$/.test(text)) return false;
  const redirect = text.search(/[<>]/);
  if (redirect >= 0 && isSecret(text.slice(redirect))) return false;
  // Nothing takes the names it prints: the pipe after it, a group or substitution around it, or `$_`.
  if (later.some((stage) => !NAME_FILTER.test(stage) || filterOpens(stage))) return false;
  if (GROUP_OPENS.test(before.replace(PATH_BUILDER, " ")) && GROUP_CLOSES.test(after.replace(PATH_BUILDER, " "))) return false;
  return !/\$(_\b|\{_\})/.test(after);
}

/**
 * The line with git's global options removed, so a rule anchored on `git <verb>` sees the
 * verb. `git -C . reset --hard`, `git -c k=v merge x` and `git -C . push origin HEAD:main`
 * each put an option between `git` and its verb, and every git rule below missed them.
 */
const GIT_OPTION_WITH_VALUE =
  /^\s+(?:-C|-c|--git-dir|--work-tree|--namespace|--exec-path|--config-env)(?:=(?:"[^"]*"|'[^']*'|\S+)|\s+(?:"[^"]*"|'[^']*'|\S+))/;
const GIT_OPTION_FLAG = /^\s+(?:--no-pager|--paginate|--bare|--no-replace-objects|--literal-pathspecs|--no-optional-locks|-P|-p)(?=\s|$)/;
function stripGitGlobals(text) {
  let out = "";
  let cursor = 0;
  const git = /\bgit(?=\s)/g;
  for (let m = git.exec(text); m; m = git.exec(text)) {
    const after = m.index + 3;
    out += text.slice(cursor, after);
    let rest = text.slice(after);
    for (let opt = rest.match(GIT_OPTION_WITH_VALUE) ?? rest.match(GIT_OPTION_FLAG); opt; opt = rest.match(GIT_OPTION_WITH_VALUE) ?? rest.match(GIT_OPTION_FLAG)) {
      rest = rest.slice(opt[0].length);
    }
    cursor = text.length - rest.length;
    git.lastIndex = cursor;
  }
  return out + text.slice(cursor);
}
const gitScanned = stripGitGlobals(scanned);
/** The same line with its continuations joined, as bash (a backslash) and PowerShell (a backtick) read it. */
const joinedScans = [/\\\r?\n/g, /`\r?\n/g].map((continuation) => stripGitGlobals(scanned.replace(continuation, "")));
/** A redirect that hides nothing: to /dev/null, or one stream into another (`2>&1`). */
const QUIET_REDIRECT = /(?:(?<=\s)\d)?(?:>>?|&>)\s*\/dev\/null(?=[\s;&|)]|$)|(?:(?<=\s)\d)?>&\d(?=[\s;&|)]|$)/g;
/**
 * The arguments of every `git <verb>` in both readings of the line, quiet redirects removed. `continued`:
 * they stop at the other shell's line continuation, dropped here, so the other reading has the rest.
 */
function gitCalls(verb) {
  return joinedScans.flatMap((joined) => {
    const text = joined.replace(QUIET_REDIRECT, " ");
    return [...text.matchAll(new RegExp(`\\bgit\\s+${verb}\\b([^\\n;&|]*)(&>)?`, "g"))].map((m) => {
      const continued = text[m.index + m[0].length] === "\n" && /\s[\\`]\r?$/.test(m[1]);
      return { args: continued ? m[1].replace(/[\\`]\r?$/, "") : m[1], continued, toFile: Boolean(m[2]), before: text.slice(0, m.index) };
    });
  });
}
/**
 * Each simple command's words in both readings, for a rule whose words may have options between them:
 * one pass, where a pattern spanning the gaps backtracks for minutes on a long line. Each reading is
 * split twice, as it stands (a command inside `bash -c "…"`) and with each quoted value one word (`"a;b"`).
 */
const commandWords = joinedScans
  .flatMap((t) => [t, t.replace(/"(?:\\.|[^"\\\n])*"|'[^'\n]*'/g, (q) => q.slice(1, -1).replace(/[\s;&|]/g, "_"))])
  .flatMap((t) => t.split(/[\n;&|]/))
  .map((c) => c.replace(/["'`()\\]/g, " ").split(/\s+/).filter(Boolean).map((w) => w.toLowerCase()));
/** A mistyped workflow gets the stricter rules: the guards never run validateConfig. */
const TEAM_RULES = config.project.workflow !== "solo";

/**
 * The branch checked out where the command runs — what a bare `git push` sends, under git's
 * default push mode. Codex runs a hook in the session's folder but a command in its own
 * `workdir`, which the payload's `cwd` names, so that is where to ask.
 * Asked once: a line may hold hundreds of pushes.
 */
let checkedOut;
function currentBranch() {
  if (checkedOut !== undefined) return checkedOut;
  const cwd = call.cwd && existsSync(call.cwd) ? call.cwd : undefined;
  try {
    checkedOut = execSync("git rev-parse --abbrev-ref HEAD", { cwd, encoding: "utf8", stdio: ["ignore", "pipe", "ignore"] }).trim();
  } catch {
    checkedOut = "";
  }
  return checkedOut;
}

const block = (reason) => {
  console.error(`Blocked: ${reason}`);
  process.exit(2);
};

/**
 * The protected branch a `git <verb>` in the command may act on once the moves before it have run,
 * `UNKNOWN` when the text cannot say, `undefined` when there is none. Both shells' line
 * continuations are read.
 */
function movedBranch(options) {
  for (const continuation of [/\\\r?\n/g, /`\r?\n/g]) {
    const [branch] = branchesReached(scanned.replace(continuation, "").replace(QUIET_REDIRECT, " "), {
      cwd: call.cwd && existsSync(call.cwd) ? call.cwd : process.cwd(),
      powershell: /powershell/i.test(tool ?? ""),
      ...options,
    });
    if (branch !== undefined) return branch;
  }
  return undefined;
}

// --- a patch through the shell must be written out ------------------------------
// Codex puts an `apply_patch` helper on its shell's PATH. The path guard reads the files a patch
// names from the command itself, so a patch fed from elsewhere (`apply_patch "$(cat p.txt)"`,
// `apply_patch < p.txt`, a pipe, a launcher) would edit files no guard has seen. The word in any
// stage but a search's counts as running it; the one exception is a command that is nothing but
// `apply_patch` given its patch inline, as a heredoc or a single-quoted argument.
// The heredoc's delimiter is quoted, so the shell expands nothing in the body the path guard read,
// and no body line ends it early: what follows the patch would run unseen.
const INLINE_PATCH = [
  /^\s*apply_patch\s+<<\s*(['"])(\w+)\1[ \t]*\r?\n\*\*\* Begin Patch\r?\n(?:(?!\2[ \t]*\r?(?:\n|$))[^\n]*\n)*\2[ \t]*$/,
  /^\s*apply_patch\s+'\*\*\* Begin Patch\r?\n[^']*'\s*$/,
];
// Codex's helper answers to `apply_patch` and `applypatch`, and the binary itself to a flag.
const APPLY_PATCH_WORD = /(?<![\w-])apply_?patch(?![\w.-])|--codex-run-as-apply-patch/;
const runsApplyPatch = splitTopLevel(scanned, isBreak).some((piece) => {
  const pieceText = scanned.slice(piece.start, piece.end);
  return splitTopLevel(pieceText, isPipe).some((st) => {
    const text = pieceText.slice(st.start, st.end);
    return APPLY_PATCH_WORD.test(text) && !SEARCH_TOOLS.has(commandHead(tokenise(text, 0)));
  });
});
if (runsApplyPatch && !INLINE_PATCH.some((re) => re.test(command.trim()))) {
  block(
    "this runs apply_patch with a patch that is not written in the command, so the guards " +
      "cannot see which files it changes. Use the apply_patch tool, or give the whole command as " +
      "apply_patch <<'EOF' … EOF with the patch inline.",
  );
}

// --- no session the guards cannot see into -------------------------------------
// Codex can start a command with a terminal and type into it later (`write_stdin`), and no hook
// sees what it types: `bash`, then `cat .env` sent to it, would pass every rule here. So a shell,
// an interpreter or a database client started with nothing to run (or told to read its input:
// `-i`, `/dev/stdin`, `-`) is refused, wherever it starts a stage that reads no pipe or redirect,
// also when `env`, `exec`, `sudo`, `nohup` or `docker (compose) exec` starts it. Given a script,
// a `-c` or a file, it runs as before.
const SHELLS_AND_REPLS = new Set([
  "bash", "sh", "zsh", "dash", "ksh", "fish", "pwsh", "powershell", "cmd",
  "python", "python3", "node", "deno", "bun", "irb", "ruby", "perl", "php", "lua", "ghci",
]);
const ONLY_ASKS = /^(-v|-V|--version|-h|--help|-\?|--test|--run)$/;
const READS_INPUT = (a) => a === "-" || a === "/dev/stdin" || /^-[a-zA-Z]*i$/.test(a);
/** Database clients: the flags that make one run something and leave, and the flags taking a value. */
const DB_CLIENTS = {
  psql: { runs: /^(-c|--command(=.*)?|-f|--file(=.*)?|-l|--list|-V|--version|--help|-\?)$/, takesValue: /^-[hpUdfcoLTvP]$/ },
  mysql: { runs: /^(-e|--execute(=.*)?|-V|--version|--help|-\?)$/, takesValue: /^-[hPuDS]$/ },
  mariadb: { runs: /^(-e|--execute(=.*)?|-V|--version|--help|-\?)$/, takesValue: /^-[hPuDS]$/ },
  mongosh: { runs: /^(--eval(=.*)?|-f|--file(=.*)?|--version|--help)$/, takesValue: /^-[uph]$/ },
  sqlcmd: { runs: /^(-Q|-q|-i|-\?)$/, takesValue: /^-[SUPd]$/ },
  // A command after the options is what redis-cli runs; with none it waits for input.
  "redis-cli": { runs: /^(-v|--version|--help)$/, takesValue: /^(-[hpanu]|--user|--pass)$/, needsPositional: 1 },
  // `sqlite3 FILE SQL` runs the SQL; `sqlite3 FILE` waits for it.
  sqlite3: { runs: /^(-version|-help|-cmd)$/, takesValue: /^-(separator|nullvalue|newline)$/, needsPositional: 2 },
};
/** The program a launcher starts, as its words, else the words themselves. */
function launched(words) {
  const head = (words[0] ?? "").replace(/^.*[\\/]/, "").toLowerCase();
  // `timeout DURATION cmd`: the duration is no program.
  if (head === "timeout") {
    let k = 1;
    while (k < words.length && words[k].startsWith("-")) k += /^(-s|-k|--signal|--kill-after)$/.test(words[k]) ? 2 : 1;
    return launched(words.slice(k + 1));
  }
  // `command -v x` only asks where x is.
  if (head === "command" && /^-[vV]$/.test(words[1] ?? "")) return ["command"];
  if (/^(env|exec|sudo|nohup|command|time|nice|ionice|stdbuf|setsid|chrt|taskset)$/.test(head)) {
    let k = 1;
    // A flag that takes a value (`sudo -u x`, `env -C dir`) skips the value too; each launcher has its own.
    const takesValue = {
      sudo: /^(-u|-g|-C|-D|-h|-p|-r|-t|-U|--user|--group|--chdir|--host|--prompt|--role|--type|--other-user)$/,
      env: /^(-u|-C|-S|--unset|--chdir|--split-string)$/,
      nice: /^(-n|--adjustment)$/,
      ionice: /^(-c|-n|-p|--class|--classdata)$/,
      stdbuf: /^(-i|-o|-e|--input|--output|--error)$/,
      chrt: /^(-p)$/,
      taskset: /^(-p)$/,
    }[head];
    while (k < words.length && (words[k].startsWith("-") || /^[A-Za-z_][A-Za-z0-9_]*=/.test(words[k]))) {
      k += takesValue?.test(words[k]) ? 2 : 1;
    }
    return launched(words.slice(k));
  }
  if (head === "docker") {
    let k = 1;
    const skipOptions = () => {
      while (k < words.length && words[k].startsWith("-")) {
        k += /^(-f|-p|-c|-H|--file|--project-name|--project-directory|--env-file|--profile|--context|--host|--config|--log-level|--ansi|--progress|--parallel)$/.test(words[k]) ? 2 : 1;
      }
    };
    skipOptions();
    if (words[k] === "compose") {
      k++;
      skipOptions();
    }
    if (words[k] !== "exec" && words[k] !== "run") return words;
    k++;
    while (k < words.length && words[k].startsWith("-")) {
      k += /^(-u|-w|-e|-v|-p|-l|--user|--workdir|--env|--env-file|--index|--name|--network|--entrypoint|--volume|--publish|--label|--mount|--platform|--hostname)$/.test(words[k]) ? 2 : 1;
    }
    // `docker run -it image` runs the image's default command, often a shell: a session.
    if (k + 1 >= words.length && words.slice(1, k).some((w) => /^-[a-zA-Z]*i[a-zA-Z]*$|^--interactive$/.test(w))) return ["bash"];
    return launched(words.slice(k + 1));
  }
  return words;
}
function opensSessionWith(words) {
  const [rawHead, ...args] = launched(words);
  // `python3.12` is python3; `ipython` and `pgcli` are always a session.
  const head = (rawHead ?? "").replace(/^.*[\\/]/, "").replace(/\.exe$/i, "").toLowerCase().replace(/^(python\d?)\.\d+$/, "$1");
  if (/^(ipython|bpython|pgcli|mycli|litecli)$/.test(head)) return !args.some((a) => /^(-V|--version|--help)$/.test(a));
  if (SHELLS_AND_REPLS.has(head)) {
    if (args.some(READS_INPUT)) return true;
    return args.every((a) => a.startsWith("-") && !ONLY_ASKS.test(a)) && !args.some((a) => /^-[a-zA-Z]*c$|^--?(command|eval|file)$/i.test(a));
  }
  // The F# REPL: `dotnet fsi` with no script.
  if (head === "dotnet" && args[0] === "fsi") return args.slice(1).every((a) => a.startsWith("-"));
  const db = DB_CLIENTS[head];
  if (!db) return false;
  if (args.some((a, k) => /^(-f|--file|-i)$/.test(a) && READS_INPUT(args[k + 1] ?? ""))) return true;
  if (args.some((a) => db.runs.test(a))) return false;
  let positional = 0;
  for (let k = 0; k < args.length; k++) {
    if (db.takesValue.test(args[k])) k++;
    else if (!args[k].startsWith("-")) positional++;
  }
  return positional < (db.needsPositional ?? Infinity);
}
const opensSession = splitTopLevel(scanned, isBreak).some((piece) => {
  const pieceText = scanned.slice(piece.start, piece.end);
  const first = splitTopLevel(pieceText, isPipe)[0];
  const text = first ? pieceText.slice(first.start, first.end) : "";
  if (/</.test(text)) return false;
  const tokens = tokenise(text, 0);
  const at = tokens.findIndex((t) => t.quoted || !/^[A-Za-z_][A-Za-z0-9_]*=/.test(t.value));
  return at >= 0 && opensSessionWith(tokens.slice(at).map((t) => t.value));
});
if (opensSession) {
  block(
    "this starts an interactive shell, interpreter or database client. What is typed into it " +
      "later reaches no guard, so run the command itself, or give the program its script " +
      "(`bash -c '…'`, `python3 script.py`, `psql -c '…'`).",
  );
}

// --- secrets: .env is never read through the shell ---------------------------
// settings.json denies the Read tool on .env, but the allow-list pre-approves
// `cat *`, `grep *`, `head *`, `sed -n *` — so the shell is the open door to whatever live
// keys the file holds. Any reference to a real dotenv file is refused; `*.example` files
// are shared templates and carry no secrets, so they stay readable. The name must end there:
// `.envrc` (direnv) is another file, not a dotenv one — the same line `secret-paths.mjs` draws.
// Case is ignored, as Windows and macOS ignore it: `.ENV` opens the same file there.
const ENV_REF = /(?:^|[\s"'`=(:;|&/\\,<>@])((?:[\w.:/\\-]*[/\\])?\.env(?:\.[\w-]+)*)(?![\w-])/gi;
const namesEnv = (s) => [...s.matchAll(ENV_REF)].some((m) => !/\.example$/i.test(m[1]));
const envRefs = [...scanned.matchAll(ENV_REF)]
  .map((m) => m[1])
  .filter((ref) => !/\.example$/i.test(ref));

if (envRefs.length > 0) {
  // Existence checks reveal nothing, and creating .env from the template is the
  // documented bootstrap step — both stay allowed. Judged per segment: each segment that
  // names a dotenv file must itself be one of the two.
  const harmless = (s) =>
    onlyChecksExistence(s, namesEnv) || /^\s*(cp|Copy-Item)\s+(-[\w-]+\s+)*\.env\.example\s+\.env\s*$/i.test(s.text);
  const offending = secretSegments.find((s) => namesEnv(s.text) && !harmless(s));

  if (offending) {
    block(
      `this command touches ${envRefs[0]}, which holds live credentials. Never read, copy, ` +
        "or print it — not with cat, grep, sed, cp, or anything else. `.env.example` is the " +
        "shared template; use that. If you need a value from .env, ask the user.",
    );
  }
}

// The per-environment appsettings files are this stack's .env: they hold the database
// password and signing keys, and are not in source control. The base appsettings.json
// carries placeholders only and stays readable.
const APPSETTINGS_REF = /appsettings\.(Development|Testing|Production|Staging)\.json\b/i;
const namesAppsettings = (s) => APPSETTINGS_REF.test(s);
if (secretSegments.some((s) => namesAppsettings(s.text) && !onlyChecksExistence(s, namesAppsettings))) {
  block(
    `this command touches ${scanned.match(APPSETTINGS_REF)[0]}, which holds live credentials. ` +
      "Never read, copy, or print it. appsettings.json is the shared template; use that. If you " +
      "need a value from the per-environment file, ask the user.",
  );
}

// The same files by their Windows short names (`ENV~1`, `APPSET~1.JSO`). To git, `env~1` is also the
// commit before a branch's tip, but git prints files too (`git diff --no-index`), so none is let by.
const SHORT_REF = new RegExp(`(?:^|[\\s"'\`=(:;|&/\\\\,<>@])(${SHORT_NAME.source})`, "i");
const namesShort = (s) => SHORT_REF.test(s);
const shortRef = secretSegments.find((s) => namesShort(s.text) && !onlyChecksExistence(s, namesShort));
if (shortRef) {
  block(
    `this command names ${shortRef.text.match(SHORT_REF)[1]}, a Windows short name that may stand for a file ` +
      "holding live credentials. Name the file in full; for a git revision, write `<branch>^`.",
  );
}

// --- irreversible database loss ---------------------------------------------
// Options may sit between the words (`dotnet ef --project x database drop`), and the line may be continued.
const EF_DROP = /\bdotnet[\s-]+ef\s+database\s+drop\b/i;
const EF_REVERT_ALL = /\bdotnet[\s-]+ef\s+database\s+update\b[^\n;&|]*?\s0(?=\s|$|[;&|])/i;
function runsEfDatabase(...verbs) {
  return commandWords.some((words) => {
    let at = words.findIndex((w, i) => /(?:^|\/)dotnet-ef(?:\.exe)?$/.test(w) || (w === "ef" && /(?:^|\/)dotnet(?:\.exe)?$/.test(words[i - 1] ?? "")));
    return at >= 0 && ["database", ...verbs].every((verb) => (at = words.indexOf(verb, at + 1)) >= 0);
  });
}
if (runsEfDatabase("drop") || joinedScans.some((t) => EF_DROP.test(t))) {
  block(
    "this drops the whole database — every row in it, with no undo. Only the user can ask for " +
      "it, in the turn it happens. To reshape the schema, add a migration instead.",
  );
}

// `docker-compose` (the v1 binary) as well as `docker compose`, and options such as
// `-f docker-compose.prod.yml` between it and `down`.
if (/\bdocker[\s-]+compose\b[^\n;&|]*\sdown\b[^\n;&|]*(\s-v\b|--volumes\b)/.test(scanned)) {
  block(
    "this drops the database volume — every row in it, with no undo. Only the user can ask " +
      "for it, in the turn it happens. Stop the stack without the volume flag to keep the " +
      "data.",
  );
}

// Reverting to migration 0 runs every Down() — each table dropped in turn. The same loss
// as `database drop`, spelled as an update.
// The target is the first positional argument wherever it sits among the options.
if (runsEfDatabase("update", "0") || joinedScans.some((t) => EF_REVERT_ALL.test(t))) {
  block(
    "`dotnet ef database update 0` reverts every migration, dropping every table and its rows. " +
      "Only the user can ask for it, in the turn it happens. To undo one migration, name the one before it.",
  );
}

if (/\bdocker\s+volume\s+(rm|prune)\b/.test(scanned)) {
  block(
    "removing a Docker volume destroys the data directory inside it — the same total loss " +
      "as `docker compose down -v`, by another route. Stop the stack without the volume " +
      "flag, which keeps the data.",
  );
}

if (/\b(DROP\s+(TABLE|DATABASE|SCHEMA)|TRUNCATE\s+(TABLE\s+)?\w)/i.test(scanned)) {
  block(
    "this contains a destructive SQL statement. Change the schema through this project's " +
      "own migration path, not by hand against the live database. If data really must be " +
      "dropped, say so and let the user decide.",
  );
}

if (/\bALTER\s+TABLE\s+[\w."]+\s+DROP\b/i.test(scanned)) {
  block(
    "dropping a column loses its data and cannot be undone. Change the schema through this " +
      "project's own migration path instead.",
  );
}

// DELETE has no schema equivalent to point at, so it is only refused where it actually
// runs against the database — a psql invocation. SQL inside application source reaches
// the disk through Write/Edit, not through here.
if (/\bpsql\b/.test(scanned) && /\bDELETE\s+FROM\b/i.test(scanned)) {
  block(
    "this deletes rows from the live database, and what it removes is usually expensive to " +
      "rebuild. Only the user can ask for it, in the turn it happens.",
  );
}

// --- destroying uncommitted work ----------------------------------------------
if (/\bgit\s+reset\b[^\n]*--hard\b/.test(gitScanned)) {
  block(
    "`git reset --hard` throws away every uncommitted change in the working tree, " +
      "including work this session has not shown the user yet. Use `git stash` if you need " +
      "a clean tree, or `git checkout -- <path>` for one file.",
  );
}

if (/\bgit\s+clean\b[^\n]*-[a-z]*[fx]/.test(gitScanned)) {
  block(
    "`git clean -f` deletes untracked files outright — including anything written this " +
      "session that was never staged. Remove the specific paths you meant instead.",
  );
}

// `git checkout -- .` and `git restore .` are `reset --hard` for the working tree, by
// another name. Naming files is fine; a whole-tree pathspec is not. `restore --staged`
// alone only unstages, and stays allowed.
for (const s of segments.map(stripGitGlobals)) {
  const m = /\bgit\s+(checkout|restore)\b(.*)$/.exec(s);
  if (!m) continue;
  const args = m[2].trim().split(/\s+/).filter(Boolean).map((t) => t.replace(/^['"]|['"]$/g, ""));
  const wholeTree = args.some((t) => t === "." || t === "./" || t === "*" || t === ":/");
  const unstageOnly = m[1] === "restore" && args.some((t) => /^(--staged|-S)$/.test(t)) && !args.some((t) => /^(--worktree|-W)$/.test(t));
  if (wholeTree && !unstageOnly) {
    block(
      `\`git ${m[1]} .\` throws away every uncommitted change in the tree, the same loss as ` +
        "`git reset --hard`. Name the files you mean, or `git stash` to set work aside.",
    );
  }
}

if (/\bgit\s+stash\s+clear\b/.test(gitScanned)) {
  block("`git stash clear` deletes every stash at once, with no undo. Drop the one you mean by name.");
}

// `find` and `sed -n` are pre-approved in settings.json as reads. `find` writes through
// -delete and its -fprint family, and runs anything through -exec; only the read-only
// commands below may follow -exec unprompted. For `sed -n`, the common write (-i) is refused
// here; its script-level `w`/`e` commands are not parsed, which is why the allow-list stays
// narrow to the `-n` form.
const FIND_READ_ONLY_EXEC = /^(grep|egrep|fgrep|rg|cat|head|tail|wc|ls|stat|file|echo|printf|basename|dirname|realpath|sha1sum|sha256sum|md5sum)$/;
for (const s of segments) {
  if (!/^\s*find\b/.test(s)) continue;
  const runs = [...s.matchAll(/\s-(?:exec|execdir|ok|okdir)\s+(\S+)/g)].map((m) => m[1].replace(/^.*[\\/]/, ""));
  if (/\s-(delete|fprint0?|fprintf|fls)\b/.test(s) || runs.some((cmd) => !FIND_READ_ONLY_EXEC.test(cmd))) {
    block(
      "`find` is approved as a read, and this makes it write or run something — `-delete`, `-fprint`, or " +
        "`-exec` with a command that is not a read. List the paths, then act on them by name.",
    );
  }
}
if (segments.some((s) => /^\s*sed\s+-n\b/.test(s) && /\s(-[a-zA-Z]*i\b|--in-place\b)/.test(s))) {
  block("`sed -n` is approved as a read; with `-i` it edits files in place without the prompt. Use the Edit tool.");
}

// `git branch -D` deletes a branch whether or not it was merged — the only copy of its
// commits, if it was never pushed. So does any delete flag beside a force flag (`-d -f`). `-d`
// alone refuses an unmerged branch and stays allowed.
// `hooks.allowBranchForceDelete` opens it for branches named in the command, never a protected one.
// Only plain names are let by, rather than known tricks refused: a redirect, a bracket or an escape
// can hide a name from this check, and one the shell builds or `xargs` adds could be any branch.
const PLAIN_ARGUMENT = /^(["']?)(?:--?[A-Za-z][\w-]*|--|\w[\w./#+-]*)\1$/;
function forceDeletes(args) {
  const flags = args.replace(/["'\\]/g, "").split(/\s+/).filter((t) => t.startsWith("-"));
  const has = (short, long) =>
    flags.some((t) => (t.startsWith("--") ? t.length > 2 && long.startsWith(t) : new RegExp(`^-[a-zA-Z]*${short}`).test(t)));
  return flags.some((t) => /^-[a-zA-Z]*D/.test(t)) || (has("d", "--delete") && has("f", "--force"));
}
for (const { args, continued, toFile, before } of gitCalls("branch")) {
  if (!forceDeletes(args)) continue;
  if (config.hooks?.allowBranchForceDelete !== true) {
    block("`git branch -D` deletes a branch even when its commits are merged nowhere. Use `git branch -d`, which refuses an unmerged branch.");
  }
  const tokens = args.split(/\s+/).filter(Boolean);
  const names = tokens.map((t) => t.replace(/["']/g, "")).filter((t) => !t.startsWith("-"));
  if ((names.length === 0 && !continued) || toFile || !tokens.every((t) => PLAIN_ARGUMENT.test(t)) || /\bxargs\b/.test(before)) {
    block("`git branch -D` is allowed here only as a plain command naming each branch: `git branch -D feat/x fix/y`, with no brackets, variables, `xargs` or redirect to a file.");
  }
  // Any letter case: on Windows and macOS `MAIN` opens the same ref file as `main`.
  const kept = names.find((n) => SHARED_PROTECTED.some((p) => p.toLowerCase() === n.toLowerCase().replace(/^refs\/heads\//, "")));
  if (kept) block(`\`${kept}\` is a protected branch, which \`git branch -D\` never deletes.`);
}

// --- history rewrites and blind staging --------------------------------------
// `-f` bundled with other short flags (`-uf`) and a `+` on a refspec force just the same.
// A redirect to a file names no ref, wherever it sits, and neither does a comment.
const dropRedirects = (args) => dropComments(args).replace(/(?:(?<=\s)\d)?>>?\s*[^\s>]+/g, " ");
const pushes = gitCalls("push").map((p) => ({ ...p, args: dropRedirects(p.args) }));
if (
  pushes.some(
    ({ args }) =>
      /(--force\b|--force-with-lease\b|--force-if-includes\b|(^|\s)-[a-zA-Z]*f[a-zA-Z]*(\s|$))/.test(args) ||
      args.trim().split(/\s+/).some((t) => /^\+\S/.test(t)),
  )
) {
  block(
    "`git push --force` rewrites remote history. Push normally, or if the branch really " +
      "needs a rewrite, ask the user first.",
  );
}

// Blind staging, however it is spelled: `-A`, `--all`, bundled (`-vA`), or `.`/`*` after a
// `--` separator.
if (/\bgit\s+add\b(?:\s+-[\w-]+)*(?:\s+--)?\s+(-[a-zA-Z]*A[a-zA-Z]*\b|--all\b|\.\/?(\s|$)|\*(\s|$))/.test(gitScanned)) {
  block(
    "`git add -A` / `git add .` / `git add *` stages everything, including unrelated edits " +
      "and scratch " +
      "files. Run `git status` and stage the specific paths that belong to this change.",
  );
}

// --- nothing reaches the protected branch without the owner --------------------
// `git push origin HEAD:main` puts unreviewed work on the default branch without ever
// checking it out, so a check on the *current* branch would never see it. The destination
// of every refspec is inspected instead. Which branches are protected: the base branch pull
// requests target, `project.branch` when agentic.config.json names one, and the usual
// default names.
//
// A push that names no refspec — `git push`, `git push origin` — sends the current branch,
// and so does a refspec of `HEAD`. Checking only named refspecs let a bare `git push` from a
// checkout of main through, and main is the work branch whenever `project.branch` is unset.
const PROTECTED_BRANCHES = new Set(SHARED_PROTECTED);
// When neither reading reaches the end of the command, a push naming no ref is judged as a bare one.
const allContinued = pushes.every((p) => p.continued);
/** The branches a push's arguments name on the remote; `null` for whichever is checked out when it runs. */
function pushDestinations(args, continued) {
  // Quotes are the shell's, not the ref's: `'main'`, `HEAD:"main"` and the `main"` left by
  // `bash -c "git push origin main"` all push to main, and each slipped past unstripped.
  const tokens = args
    .trim()
    .split(/\s+/)
    // The backtick that closes a substitution too; one that opens it says the name is built.
    .map((t) => t.replace(/["'(){}\\]/g, "").replace(/(?<=[^`])`$/, ""))
    .filter(Boolean);
  // Options that take a value, so the value is not read as a remote or refspec.
  const positional = [];
  for (let i = 0; i < tokens.length; i++) {
    if (/^(-o|--push-option|--repo|--receive-pack|--exec)$/.test(tokens[i])) {
      i++;
      continue;
    }
    if (!tokens[i].startsWith("-")) positional.push(tokens[i]);
  }
  const refspecs = positional.length > 1 ? positional.slice(1) : continued && !allContinued ? [] : ["HEAD"];
  // `:` alone pushes every branch both sides have.
  if (tokens.some((t) => /^--(all|branches|mirror)$/.test(t)) || refspecs.some((t) => /^\+?:$/.test(t))) return [...PROTECTED_BRANCHES];
  return refspecs.map((token) => {
    const destination = (token.includes(":") ? token.split(":").pop() : token)
      .replace(/^\+/, "")
      .replace(/^(?:refs\/)?heads\//, "");
    // A name the shell builds whole is most often the current branch's; `v$VERSION` is not.
    return destination === "HEAD" || destination === "@" || /^[$`]/.test(destination) ? null : destination;
  });
}
const OWNER_PUSHES =
  config.project.workflow === "team"
    ? "In a team it moves through a pull request: push a branch of your own and give them the PR URL (`pnpm pr`)."
    : "Leave the commits local, tell them what is waiting, and give them the command to run " +
      "themselves (`! git push` in this prompt).";
for (const { args, continued } of pushes) {
  for (const named of pushDestinations(args, continued)) {
    const destination = named ?? currentBranch();
    if (PROTECTED_BRANCHES.has(destination)) {
      block(`this pushes straight to \`${destination}\`. That branch only ever moves when the repo owner moves it. ${OWNER_PUSHES}`);
    }
  }
}
// The branch above is the one checked out now. A line that first goes elsewhere pushes from there:
// `git switch main && git push`, `cd ../main && git push`, `git -C ../main push`.
if (pushes.length) {
  const branch = movedBranch({
    verb: "push",
    protectedNames: [...PROTECTED_BRANCHES],
    usesCurrent: (args, continued) => pushDestinations(dropRedirects(args), continued).includes(null),
  });
  if (branch !== undefined) {
    const retry = "name the branch (`git push origin feat/x`), or run the push as a command of its own once you are on it.";
    block(
      branch === UNKNOWN
        ? `this moves to another branch or folder and then pushes without naming a branch, so what it pushes cannot be checked. Instead, ${retry}`
        : `this moves to \`${branch}\` and may push it, and that branch only ever moves when the repo owner moves it. ` +
            `To push another branch, ${retry} To push \`${branch}\`: ${OWNER_PUSHES}`,
    );
  }
}

// Recovery is a real `git merge --abort` / `--continue`, and nothing else. Matching the
// bare flags anywhere in the command let any text that merely carries them slip past the
// two rules below: `git commit -m "handle --continue"` on main was allowed to commit.
// That is exactly how an over-broad exemption quietly disables the guard it belongs to.
const MERGE_RECOVERY = /\bgit\s+merge\s+--(?:abort|continue)\b/g;

// --- merging a pull request is the repo owner's, always -----------------------
// They said it plainly: they merge their own PRs. No script, agent, or API call here
// may do it for them. This holds even under --permission-mode bypassPermissions.
// `gh api` reaches the same endpoint with no host in the command, and GraphQL by mutation name.
if (
  /(?:api\.bitbucket\.org|api\.github\.com)[^\n]*\/(?:pullrequests|pulls)\/[^\n]*\/merge/.test(scanned) ||
  /\bgh\s+api\b[^\n]*\/pulls\/[^\s/]+\/merge\b/.test(scanned) ||
  /\bgh\s+api\b[^\n]*\bmergePullRequest\b/.test(scanned)
) {
  block(
    "this merges a pull request through a hosting API. Merging is the repo owner's " +
      "call — they merge their own PRs. Open the PR and hand them the URL instead.",
  );
}

// `\b` after the verb also fires on the read-only plumbing — `merge-base`, `merge-tree`,
// `merge-file` — none of which move a branch. Require the next character to be neither a
// word character nor a hyphen, so only the real merge is caught.
// `hooks.allowLocalMerge` opens the local merge alone: pushing the result to a protected branch and
// merging a pull request stay refused, and so does a merge on the base branch a team shares.
// The branch is read before the command runs, so a command that first moves to another branch or
// folder would merge, and push, somewhere this never looked: those steps are run one at a time.
const merges = joinedScans.some((t) => /\bgit\s+merge(?![-\w])/.test(t.replace(MERGE_RECOVERY, " ")));
const mergeOpen = config.hooks?.allowLocalMerge === true;
if (merges && mergeOpen) {
  const moves =
    joinedScans.some((t) => /\bgit\s+(?:checkout|switch|symbolic-ref)\b/.test(t)) ||
    /(?:^|[\s;&|({"'])(?:cd|chdir|pushd|popd|sl|Set-Location|Push-Location|Pop-Location)(?=\s|$)/im.test(scanned) ||
    /\bgit\b[^\n;&|]*\s(?:-C|--git-dir|--work-tree)\b|\bGIT_(?:DIR|WORK_TREE)\b/.test(scanned);
  if (moves && (TEAM_RULES || joinedScans.some((t) => /\bgit\s+push\b/.test(t)))) {
    block(
      "this moves to another branch or folder and merges in one command, so the branch it lands on cannot be " +
        "checked. Switch first, then run the merge, and any push, each as a command of its own.",
    );
  }
}
if (merges && !(mergeOpen && !(TEAM_RULES && currentBranch() === BASE_BRANCH))) {
  block(
    config.project.workflow === "team"
      ? "merging branches is the repo owner's call. Leave the branch as it is and give them " +
          "the PR URL (`pnpm pr`) so they can review and merge it themselves."
      : "merging branches is the repo owner's call. Leave the branch as it is and give them " +
          "the exact command to run themselves (`! git merge --ff-only <branch>` in this prompt).",
  );
}

// gh takes `-R owner/repo` before either word.
const mergesPr = commandWords.some((words) =>
  words.some((w, i) => {
    if (!/(?:^|\/)gh(?:\.exe)?$/.test(w)) return false;
    let k = i + 1;
    return ["pr", "merge"].every((verb) => {
      while (words[k]?.startsWith("-")) k += /^(?:-r|--repo)$/.test(words[k]) ? 2 : 1;
      return words[k++] === verb;
    });
  }),
);
if (mergesPr || joinedScans.some((t) => /\bgh\s+pr\s+merge\b/.test(t))) {
  block("merging a pull request is the repo owner's call. Hand them the PR URL instead.");
}

// --- in a team, not even a commit lands on the base branch ----------------------------
// Solo builds on whatever is checked out, base included. A team's base moves only through
// pull requests, so a commit made on it can be neither pushed (the rule above) nor undone
// without `reset --hard` (refused too) — refusing it here is cheaper than that dead end.
// `commit-tree` only writes an object and stays allowed.
if (
  TEAM_RULES &&
  /\bgit\s+commit(?![-\w])/.test(gitScanned) &&
  currentBranch() === BASE_BRANCH
) {
  block(
    `this commits on \`${BASE_BRANCH}\`, the base branch a team shares (\`project.workflow: "team"\`). ` +
      "Create a branch of your own first (`git switch -c <type>/<slug>`) and commit there.",
  );
}
// As with a push: `git switch main && git commit` commits on the branch the line has moved to.
if (TEAM_RULES && joinedScans.some((t) => /\bcommit\b/.test(t))) {
  const branch = movedBranch({ verb: "commit", protectedNames: [BASE_BRANCH] });
  if (branch !== undefined) {
    block(
      branch === UNKNOWN
        ? "this moves to another branch or folder and then commits, so the branch it commits on cannot be checked. " +
            "Move first, then run the commit as a command of its own."
        : `this moves to \`${branch}\` and may commit there, and that is the base branch a team shares. ` +
            "Commit on a branch of your own: join the steps that reach it with `&&`, or run the commit as a command of its own once you are on it.",
    );
  }
}

// --- committing on the work branch is allowed, deliberately ----------------------
// Work is built in place on the work branch rather than on a branch per task, so a commit
// there is normal. The review gate did not disappear, it moved — from "before the
// merge" to "before the push". What still holds the line is the push rule above, which
// refuses a protected branch as a destination by any refspec, so local commits pile up and
// nothing reaches a protected branch until the owner pushes it themselves.
//
// `git merge` has its own rule above, which only `hooks.allowLocalMerge` opens.

// --- rules this project added for itself --------------------------------------
// `hooks.deniedCommands` in agentic.config.json: `{ "pattern": "...", "message": "..." }`.
// Anything genuinely dangerous about *this* product — a script that writes to production,
// a command that spends money — belongs here rather than in a shared guard, and gets a
// block case and a neighbouring allow case in hook-tests.mjs like every rule above.
for (const rule of config.hooks.deniedCommands ?? []) {
  let pattern;
  try {
    pattern = new RegExp(rule.pattern, rule.flags ?? "");
  } catch {
    continue; // a broken rule must not take the whole guard down with it
  }
  if (pattern.test(scanned)) block(rule.message ?? `this matches a denied command pattern (${rule.pattern}).`);
}

process.exit(0);
