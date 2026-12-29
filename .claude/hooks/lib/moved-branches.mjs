/**
 * Which branches a command's pushes or commits may act on. `git switch main && git push` run from a
 * feature branch pushes main, so the branch checked out before the command runs is not enough: the
 * line is walked command by command, keeping the folder and each checkout's branch as it goes.
 *
 * A later move replaces an earlier one only while `&&` joins it to the push or commit, since then its
 * failure stops that too. After `;`, `||`, `|`, `&` or a newline both stay possible. A relative `cd` is
 * read from where the one before it leads: one into a folder that exists is taken to have worked.
 *
 * It reads text, as the guard does: a move made by an alias, a script or another program is not seen.
 */
import { execFileSync } from "node:child_process";
import { existsSync } from "node:fs";
import { homedir } from "node:os";
import { resolve } from "node:path";

/** Where the text cannot say which folder or branch a command ends up on. */
export const UNKNOWN = Symbol("unknown");

const SHELL = /^(?:ba|z|da|k)?sh$|^(?:pwsh|powershell|cmd)$/;
const EVAL = /^(?:eval|invoke-expression|iex)$/;
const PREFIX = /^(?:[!{}]|if|then|do|else|elif|while|until|time|command|builtin|exec|nohup|sudo|env|timeout|nice|stdbuf|setsid)$|^\w+=/;
const PRINTS = /^(?:echo|printf|write-host|write-output)$/;
const ENTER = /^(?:cd|chdir|pushd|sl|set-location|push-location)$/;
const LEAVE = /^(?:popd|pop-location)$/;
const ROOT = "\u0001";
const HERE = "\u0002";

const gitAnswers = new Map();
function askGit(folder, ...args) {
  const key = [folder, ...args].join("\0");
  if (!gitAnswers.has(key)) {
    let answer = "";
    try {
      answer = execFileSync("git", args, { cwd: folder, encoding: "utf8", stdio: ["ignore", "pipe", "ignore"] }).trim();
    } catch {
      // No repository there, or no such branch.
    }
    gitAnswers.set(key, answer);
  }
  return gitAnswers.get(key);
}

/** A value the line changes: where it stands, where it stood before, and what else it may still be. */
class Track {
  constructor(at) {
    this.at = at;
    this.previous = UNKNOWN;
    this.replaced = new Set();
    this.maybe = new Set();
  }
  move(to, optional) {
    (optional ? this.maybe : this.replaced).add(this.at);
    this.previous = this.at;
    this.at = to;
  }
  /** What follows runs even when the last move failed. */
  loosen() {
    for (const value of this.replaced) this.maybe.add(value);
    this.replaced.clear();
  }
  copy() {
    const copy = new Track(this.at);
    copy.previous = this.previous;
    copy.replaced = new Set(this.replaced);
    copy.maybe = new Set(this.maybe);
    return copy;
  }
  all() {
    return new Set([this.at, ...this.maybe]);
  }
}

// `\"…\"` first: a quoted value inside a script that is itself in quotes (`bash -c "… \"x\""`).
const QUOTED = String.raw`\\"(?:(?!\\")[^\n])*\\"|\\.|"(?:\\.|[^"\\])*"|'[^']*'`;
/** The text without its comments. A `#` in quotes is no comment: `-o "see #12" origin main` names main. */
export const dropComments = (text) =>
  text.replace(new RegExp(`${QUOTED}|(^|[\\s;&|()])#[^\\n]*`, "g"), (all, before) => (before === undefined ? all : before));
/** A redirect and its file blanked, so positions hold; an arrow in quotes (`"->"`) is left alone. */
const blankRedirects = (text) =>
  text.replace(new RegExp(`(${QUOTED})|(?:(?<=\\s)\\d)?(?:>>?|<)[ \\t]*(?:"[^"]*"|'[^']*'|[^\\s<>"']+)`, "g"), (all, quoted) =>
    quoted ? all : " ".repeat(all.length),
  );

/** What stands before a quoted script: `bash -c`, `sh -euo pipefail -c`, `eval`. */
const TAKES_SCRIPT = /(?:^|[^\w.-])(?:(?:ba|z|da|k)?sh|eval)(?:\.exe)?(?:\s+[-+\w]+)*\s+\$?$/;
/**
 * Bash's backticks written as `$(…)`, which the walk splits on. One escaped or in single quotes runs
 * nothing, unless the quoted text is itself a script (`bash -c '…'`), which the inner shell reads.
 */
const dollarSubstitutions = (text) =>
  text.replace(/\\.|"(?:\\.|[^"\\])*"|'[^']*'|`[^`]*`/gs, (all, at) => {
    if (all[0] === "`") return `$(${all.slice(1, -1)})`;
    if (all[0] === "\\" || !all.includes("`")) return all;
    const isScript = TAKES_SCRIPT.test(text.slice(Math.max(0, at - 100), at));
    if (all[0] === "'") return isScript ? `'${dollarSubstitutions(all.slice(1, -1))}'` : all;
    if (isScript) return all.replace(/\\?`([^`]*?)\\?`/g, (pair, run) => `$(${run})`);
    return all.replace(/\\.|`([^`]*)`/gs, (part, run) => (run === undefined ? part : `$(${run})`));
  });

/** How many times `quote` opens or closes a string here; in double quotes an escaped one does neither. */
const quotesIn = (text, quote) => (quote === '"' ? text.replace(/[\\`]./g, "") : text).split(quote).length - 1;

/** Words with their positions; a quoted value is part of one word, a quote left open by a split is not special. */
const wordsOf = (text) => [...text.matchAll(/(?:"[^"]*"|'[^']*'|[^\s"']|["'])+/g)].map((m) => ({ raw: m[0], end: m.index + m[0].length }));
const plain = (word) => word.replace(/["']/g, "");
const program = (word) => plain(word).replace(/^[\\`{]+(?=.)/, "").replace(/^.*[\\/]/, "").replace(/\.exe$/i, "").toLowerCase();

function enter(from, word) {
  const path = plain(word)
    .replace(ROOT, () => (from === UNKNOWN ? "$" : askGit(from, "rev-parse", "--show-toplevel") || from))
    .replace(HERE, () => (from === UNKNOWN ? "$" : from))
    .replace(/^~(?=[\\/]|$)/, () => homedir())
    .replace(/^\/([a-zA-Z])(?=\/|$)/, (all, drive) => (process.platform === "win32" ? `${drive}:/` : all));
  const absolute = resolve("/", path) === resolve(path);
  if (/[$`]/.test(path) || (from === UNKNOWN && !absolute)) return UNKNOWN;
  const to = resolve(from === UNKNOWN ? "/" : from, path);
  // One that is not there yet may be a worktree or a clone this same line makes.
  return existsSync(to) ? to : UNKNOWN;
}

/** The branch a git command leaves checked out: its name, and whether it surely names a branch. */
function switchesTo(verb, words) {
  const args = words.map(plain).map((w) => (w.includes("{") ? w : w.replace(/\}+$/, ""))).filter(Boolean);
  const takesValue = { rebase: /^(?:--onto|-X|--strategy-option|-s|--strategy|-x|--exec)$/, "symbolic-ref": /^-m$/, checkout: /^--conflict$/, switch: /^--conflict$/ }[verb];
  const names = args.filter((a, i) => (a === "-" || !a.startsWith("-")) && !takesValue?.test(args[i - 1] ?? ""));
  if (verb === "symbolic-ref") return names[0] === "HEAD" && names[1] ? { name: names[1], sure: true } : null;
  if (verb === "rebase") return names[1] ? { name: names[1] } : null;
  if (verb === "branch") {
    if (!args.some((a) => /^(?:-[a-zA-Z]*[mM]|--move)$/.test(a)) || !names.length) return null;
    return { name: names.at(-1), sure: names.length === 1, renames: names.length > 1 ? names[0] : undefined };
  }
  if (verb !== "checkout" && verb !== "switch") return null;
  // The short flag may be bundled, and its name attached: `-qB main`, `-Bmain`.
  const creates = verb === "checkout" ? /^(?:-[a-zA-Z]*?[bB]|--orphan(?:=|$))/ : /^(?:-[a-zA-Z]*?[cC]|--(?:create|force-create|orphan)(?:=|$))/;
  const created = args.findIndex((a) => creates.test(a));
  if (created >= 0) return { name: args[created].replace(creates, "") || args[created + 1], sure: true };
  if (args.some((a) => /^(?:-[a-zA-Z]*t|--track)/.test(a))) return { name: names[0]?.replace(/^[^/]+\//, ""), sure: true };
  // `git checkout main a.txt`, `git checkout main -- a.txt` and `-p` restore files and stay on the branch.
  if (verb === "checkout" && (names.length > 1 || args.some((a) => /^(?:-p|--patch)$/.test(a)))) return null;
  return { name: names[0], sure: verb === "switch" };
}

/**
 * Every protected branch that may be checked out where `text` runs `git <verb>`, with `UNKNOWN` among
 * them when it cannot be told. `usesCurrent(args)` says whether the arguments leave the branch to git,
 * which a push's may not.
 */
export function branchesReached(text, { verb: wanted, cwd, powershell, protectedNames, usesCurrent = () => true }) {
  const uncommented = dropComments(text);
  const line = (powershell ? uncommented : dollarSubstitutions(uncommented))
    .replace(/\$\(\s*git\s+rev-parse\s+--show-toplevel\s*\)/g, ROOT)
    .replace(/\$(?:PWD\b|\{PWD\})/g, HERE)
    // The `&` of a redirect separates nothing.
    .replace(/(?:(?<=\s)\d)?>&[\d-]/g, " ")
    .replace(/&>/g, " >");
  let folder = new Track(cwd);
  const branches = new Map();
  const outer = [];
  const entered = [];
  const reached = new Set();
  let afterOr = false;
  let otherGitDir = false;
  // The `bash -c "…"` being read: the quote around its script, and the folder to go back to after it.
  let shell = null;

  const branchIn = (at) => {
    const key = at === UNKNOWN ? at : askGit(at, "rev-parse", "--show-toplevel") || at;
    if (!branches.has(key)) branches.set(key, new Track(at === UNKNOWN ? at : askGit(at, "rev-parse", "--abbrev-ref", "HEAD")));
    return branches.get(key);
  };
  const isProtected = (name) => protectedNames.some((p) => p.toLowerCase() === name.toLowerCase());

  function runGit(words, start, inOtherFolder) {
    let i = 0;
    let places = [...folder.all()];
    for (; words[i]?.raw.startsWith("-"); i++) {
      const option = words[i].raw;
      if (option === "-C") {
        const to = words[++i]?.raw ?? "";
        places = places.map((from) => enter(from, to));
      } else if (/^--git-dir/.test(option)) {
        places = [UNKNOWN];
        if (option === "--git-dir") i++;
      } else if (/^(?:-c|--work-tree|--namespace|--config-env)$/.test(option)) i++;
    }
    if (inOtherFolder || otherGitDir) places = [UNKNOWN];
    // Two folders the text does not name are not the same one.
    if (places.includes(UNKNOWN) && folder.at !== UNKNOWN) branches.delete(UNKNOWN);
    const verb = plain(words[i]?.raw ?? "").replace(/[}`]+$/, "");
    if (verb === wanted) {
      const rest = line.slice(start + words[i].end);
      const args = /^[^\n;&|]*/.exec(rest)[0];
      const continued = rest[args.length] === "\n" && /\s[\\`]\r?$/.test(args);
      if (usesCurrent(args, continued)) for (const at of places) for (const branch of branchIn(at).all()) reached.add(branch);
      return;
    }
    const target = switchesTo(verb, words.slice(i + 1).map((w) => w.raw));
    if (!target?.name) return;
    for (const at of places) {
      const track = branchIn(at);
      // No branch name holds a backslash: `ma\in` is main to the shell.
      let name = target.name.replace(/\\/g, "").replace(/^(?:refs\/)?heads\//, "");
      let sure = target.sure;
      if (name === "-" || name === "@{-1}") {
        name = track.previous;
        sure = true;
      } else if (/^@\{-/.test(name)) {
        name = UNKNOWN;
      } else if (/[$`]|\{[^{},]*,/.test(name)) {
        // `feat/$NAME` can be no protected branch; `$NAME` and `{main,}` can.
        const written = name.replace(/[$`{].*$/s, "").toLowerCase();
        if (protectedNames.some((p) => p.toLowerCase().startsWith(written))) name = UNKNOWN;
      }
      // Renaming some other branch leaves this one checked out.
      if (target.renames && target.renames !== track.at && name !== UNKNOWN && !isProtected(name)) continue;
      // `git checkout notes.txt` restores a file: only a branch git knows replaces the one before.
      sure ||= name === UNKNOWN || isProtected(name) || (at !== UNKNOWN && askGit(at, "rev-parse", "--verify", "--quiet", `refs/heads/${name}`) !== "");
      if (sure) track.move(name, afterOr || places.length > 1);
    }
  }

  function run(piece, start) {
    let words = wordsOf(blankRedirects(piece));
    // A comment inside `bash -c "…"` is still in the text.
    const comment = words.findIndex((w) => w.raw.startsWith("#"));
    if (comment >= 0) words = words.slice(0, comment);
    if (words.some((w) => /^["']?(?:\$env:)?GIT_DIR(?:=|$)/i.test(w.raw))) otherGitDir = true;
    let head = 0;
    let inOtherFolder = false;
    let prefixed = false;
    const skipPrefixes = () => {
      while (words[head]) {
        const word = plain(words[head].raw);
        if (/^(?:-C|--chdir)/.test(word)) inOtherFolder = true;
        // After a prefix: its options (`-c`, `/c`, `-o pipefail`) and `timeout`'s duration.
        if (!PREFIX.test(word) && !(prefixed && /^[-+]|^\/[a-z]$|^\d+(?:\.\d+)?[smhd]?$/i.test(word))) break;
        prefixed = true;
        head += /^[-+][a-zA-Z]*[oO]$/.test(word) ? 2 : 1;
      }
    };
    skipPrefixes();
    const runner = words[head] ? program(words[head].raw) : "";
    if (SHELL.test(runner) || EVAL.test(runner)) {
      // A shell of its own keeps its folder to itself, up to the quote that closes its script.
      const { end } = words[head];
      const script = piece.slice(end);
      if (SHELL.test(runner) && !shell) {
        shell = { quote: /["']/.exec(script)?.[0], folder: folder.copy(), script };
      }
      // What a shell is given in quotes is a command too: same length, so positions hold.
      words = wordsOf(blankRedirects(" ".repeat(end) + script.replace(/["']/g, " ")));
      head = 0;
      prefixed = true;
      skipPrefixes();
    }
    if (!words[head]) return;
    const name = program(words[head].raw);
    if (ENTER.test(name)) {
      const to = words.slice(head + 1).map((w) => w.raw.replace(/\}+$/, "")).find((w) => w === "-" || (w && !w.startsWith("-")));
      if (/^push/.test(name)) entered.push(folder.at);
      folder.move(to === "-" ? folder.previous : enter(folder.at, to ?? "~"), afterOr);
      if (folder.at === UNKNOWN) branches.delete(UNKNOWN);
    } else if (LEAVE.test(name)) {
      if (entered.length) folder.move(entered.pop(), afterOr);
    } else if (!PRINTS.test(name)) {
      const git = words.findIndex((w) => program(w.raw) === "git");
      if (git >= 0) runGit(words.slice(git + 1), start, inOtherFolder);
    }
  }

  let start = 0;
  let separator = "";
  for (const m of line.matchAll(/&&|\|\||[;\n|&()]|$/g)) {
    const piece = line.slice(start, m.index);
    run(piece, start);
    if (shell) {
      // The first piece closes the script by holding both quotes (or none), a later one by holding any.
      const first = shell.script !== undefined;
      const quotes = shell.quote ? quotesIn(first ? shell.script : piece, shell.quote) : 0;
      if (first ? quotes % 2 === 0 : quotes > 0) {
        folder = shell.folder;
        shell = null;
      } else shell.script = undefined;
    }
    start = m.index + m[0].length;
    // A subshell's folder ends with it, its branch does not. PowerShell's brackets keep both.
    if (m[0] === "(") outer.push(folder.copy());
    else if (m[0] === ")") {
      const before = outer.pop();
      if (before && !powershell) folder = before;
    } else if (m[0] === "\n" && !piece.trim() && /^(?:&&|\|\|)$/.test(separator)) {
      // A newline right after `&&` or `||` goes on with the chain.
      continue;
    } else if (m[0] !== "&&") {
      folder.loosen();
      for (const track of branches.values()) track.loosen();
      afterOr = m[0] === "||";
    }
    separator = m[0];
  }
  return [...reached].filter((b) => b === UNKNOWN || isProtected(b));
}
