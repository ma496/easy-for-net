import { strict as assert } from "node:assert";
import { existsSync, readdirSync, readFileSync, statSync } from "node:fs";
import { join, posix, relative } from "node:path";
import { test } from "node:test";
import { APPS, REPO_ROOT } from "../lib/project-config.mjs";

/**
 * The commands, agents and skills under `.claude/` are also what Codex and OpenCode run (their
 * copies are generated from these files), so their bodies must not tell a model to call a tool
 * only Claude Code has. Frontmatter is exempt: `allowed-tools`, `tools` and `model` are Claude
 * Code's own keys, and the generator maps them for the other harnesses.
 */

/** Claude Code tool names and mechanisms a body must not name, with the neutral wording to use. */
const CLAUDE_ONLY = [
  { re: /\bAskUserQuestion\b/, instead: "ask the user" },
  { re: /\brun_in_background\b/, instead: "a background task" },
  { re: /\b(?:TodoWrite|Task(?:Create|Update|List|Get|Stop|Output))\b/, instead: "a task list" },
  { re: /\b(?:Enter|Exit)PlanMode\b/, instead: "plan mode" },
  { re: /\bSendMessage\b/, instead: "continue the subagent" },
  { re: /\bsubagent_type\b/, instead: "the `<name>` subagent" },
  { re: /\bNotebookEdit\b/, instead: "edit the notebook" },
  { re: /\b(?:dispatch|delegate|send)\b.*\bin (?:a single|\**one\**) message\b/i, instead: "at once, in parallel" },
  { re: /\bCLAUDE_ENV_FILE\b/, instead: "the session environment" },
  { re: /\b`?(?:Agent|Task|Skill)`?\s+tools?\b/i, instead: "delegate to the `<name>` subagent / load the `<name>` skill" },
];

// A template's overlay (beside its backend) replaces some of these files in a generated project.
const ROOTS = ["", ...APPS.map((app) => `${posix.join(posix.dirname(app.backend), "overlay")}/`)].flatMap((at) =>
  ["commands", "agents", "skills"].map((kind) => `${at}.claude/${kind}`),
);

/** The text after a leading `---` frontmatter block, or the whole text when there is none. */
export function bodyOf(text) {
  const match = text.match(/^---\r?\n[\s\S]*?\r?\n---\r?\n/);
  return match ? text.slice(match[0].length) : text;
}

/** Each Claude-only name a markdown body uses, as `{ line, name, instead }`. */
export function claudeOnlyNames(text) {
  const body = bodyOf(text);
  const offset = text.length - body.length;
  const startLine = text.slice(0, offset).split("\n").length;
  // Each line is joined to the next with a single space, so a phrase wrapped across two lines
  // ("dispatch every reviewer in" / "**one** message") is caught too. A hit is reported at the
  // line it starts on, once.
  const lines = body.split("\n");
  const found = [];
  const seen = new Set();
  lines.forEach((line, i) => {
    const pair = i + 1 < lines.length ? `${line} ${lines[i + 1].trimStart()}` : line;
    for (const { re, instead } of CLAUDE_ONLY) {
      const hit = pair.match(re);
      if (!hit || hit.index >= line.length) continue; // starts on the next line: reported there
      const key = `${startLine + i}:${hit[0]}`;
      if (!seen.has(key)) {
        seen.add(key);
        found.push({ line: startLine + i, name: hit[0], instead });
      }
    }
  });
  return found;
}

function markdownUnder(dir, out = []) {
  if (!existsSync(dir)) return out;
  for (const entry of readdirSync(dir)) {
    const full = join(dir, entry);
    if (statSync(full).isDirectory()) markdownUnder(full, out);
    else if (entry.endsWith(".md")) out.push(full);
  }
  return out;
}

test("a body naming a Claude-only tool is caught, frontmatter is not", () => {
  const text = "---\nallowed-tools: Bash, AskUserQuestion\n---\n\nResolve it in one `AskUserQuestion` call.\n";
  const found = claudeOnlyNames(text);
  assert.equal(found.length, 1);
  assert.equal(found[0].name, "AskUserQuestion");
  assert.equal(found[0].line, 5);
  assert.deepEqual(claudeOnlyNames("---\ntools: Read, AskUserQuestion\n---\nAsk the user.\n"), []);
  assert.equal(claudeOnlyNames("Never with `run_in_background`.").length, 1);
  assert.equal(claudeOnlyNames("Use the Agent tool to delegate.").length, 1);
  assert.equal(claudeOnlyNames("Use the `Agent` tool.").length, 1);
  assert.equal(claudeOnlyNames("The Skill tool loads it.").length, 1);
  assert.equal(claudeOnlyNames("Call Task tool here.").length, 1);
  assert.equal(claudeOnlyNames("Track it with TaskCreate.").length, 1);
  assert.equal(claudeOnlyNames("Dispatch each tier in a single message.").length, 1);
  assert.equal(claudeOnlyNames("Delegate to them in **one** message.").length, 1);
  assert.deepEqual(claudeOnlyNames("Send one message per notification."), []);
  const wrapped = claudeOnlyNames("Then dispatch every other reviewer in\n   **one** message. Use the `Agent`\ntool.");
  assert.deepEqual(wrapped.map((h) => h.line), [1, 2]);
  assert.deepEqual(claudeOnlyNames("Delegate to the `code-reviewer` subagent."), []);
});

test("no shipped command, agent or skill body names a Claude-only tool", () => {
  const problems = [];
  for (const root of ROOTS) {
    for (const file of markdownUnder(join(REPO_ROOT, root))) {
      for (const hit of claudeOnlyNames(readFileSync(file, "utf8"))) {
        problems.push(`${relative(REPO_ROOT, file).replace(/\\/g, "/")}:${hit.line} names \`${hit.name}\`: write "${hit.instead}" instead`);
      }
    }
  }
  assert.deepEqual(problems, [], `Codex and OpenCode run these files too:\n${problems.join("\n")}`);
});
