#!/usr/bin/env node
/**
 * The one guard every coding agent runs before a tool call. Exit 2 refuses the call and stderr says
 * why; exit 0 lets it through.
 *
 * Claude Code runs it from `.claude/settings.json`, Codex from `.codex/hooks.json` and OpenCode from
 * `.opencode/plugins/guard.js`, each with the call as JSON on stdin. It covers only what cannot be
 * undone or must not be read: secret files, destructive git, dropped data, a deploy. It matches text,
 * so it stops mistakes, not an adversary; each agent's own permission prompts do the rest.
 */
import { pathToFileURL } from "node:url";

/** `.env`, `.env.local`, … but not a tracked `.example`, and the git-ignored per-environment settings. */
const SECRET_FILE = /(?:^|[^\w.])\.env(?:\.(?![\w.-]*example\b)[\w-]+)*(?![\w.-])|\bappsettings\.(?:Development|Testing|Staging|Production)\.json\b/i;
const SECRET_MESSAGE = "this file holds live secrets. Read .env.example, .env.docker.example or appsettings.json instead, and ask the user for a real value.";

/** `git`, with any global options (`-C dir`, `-c key=value`, `--no-pager`) before the subcommand. */
const GIT = String.raw`\bgit(?:\.exe)?(?:\s+-[cC]\s+\S+|\s+--?[\w-]+(?:=\S+)?)*\s+`;
/** The rest of one command: up to a separator. */
const REST = String.raw`[^\n;&|]*`;
const git = (rest) => new RegExp(GIT + rest);

const COMMANDS = [
  [git(String.raw`push\b${REST}\s(?:--force\b|--force-|-[a-zA-Z]*f|\+\S)`), "a force-push rewrites shared history. Push normally, or ask the user to run it."],
  [git(String.raw`reset\b${REST}--hard\b`), "git reset --hard discards uncommitted work. Use git stash, or ask the user."],
  [git(String.raw`clean\b${REST}\s(?:--force\b|-[a-zA-Z]*f)`), "git clean -f deletes untracked files for good. Remove the files you mean by name."],
  [git(String.raw`(?:checkout|restore)\b(?:${REST}\s)?(?:--\s+)?\.\/?(?=\s*(?:$|[\n;&|]))`), "this discards every uncommitted change. Restore the files you mean by name."],
  [git(String.raw`stash\s+(?:clear|drop)\b`), "this deletes stashed work for good. Ask the user."],
  [/\bdotnet[\s-]+ef\s+database\s+drop\b/i, "this drops the database. Ask the user."],
  [/\b(?:drop\s+(?:database|schema|table)|truncate\s+(?:table\s+)?["\w])/i, "this destroys data. Change the schema with an EF migration, or ask the user."],
  [/\bdocker(?:-compose|\s+compose)\b[^\n;&|]*\sdown\b[^\n;&|]*\s(?:-v\b|--volumes\b)|\bdocker\s+volume\s+(?:rm|prune)\b/, "this deletes the database's volume. Ask the user."],
  [/\bdeploy:vps\b|\bnode\s+\S*deploy-vps\.mjs\b/, "only the owner deploys. Tell the user the command to run."],
];

/** Prose inside a command is not run: a commit message, a heredoc written to a file, a search pattern. */
function withoutProse(command) {
  return command
    .replace(/^(?!.*\b(?:ba|z|da)?sh\b)(.*)<<-?\s*(['"]?)(\w+)\2(.*)\n[\s\S]*?\n\s*\3(?=\s|$|\))/gm, "$1$4")
    .replace(/(\bgit\b[^\n;&|]*\s(?:-[a-zA-Z]*m|--message)[\s=]+)(?:'[^']*'|"[^"$`]*")/g, "$1")
    .replace(/(\b(?:grep|rg)\b(?:\s+-[\w-]+)*\s+)(?:'[^']*'|"[^"$`]*")/g, "$1");
}

/** The files a patch adds, updates, deletes or moves to. */
const patchFiles = (patch) => [...String(patch ?? "").matchAll(/^\s*\*\*\*\s*(?:Add File|Update File|Delete File|Move to)\s*:\s*(.+?)\s*$/gm)].map((m) => m[1]);

/**
 * Why a tool call is refused, or null.
 *
 * @param {{ tool_name?: string, tool_input?: object }} call
 */
export function refusal(call) {
  const input = call?.tool_input ?? {};
  const command = typeof input.command === "string" ? input.command : "";
  // Codex's apply_patch carries its patch where a shell call carries its command.
  const isPatch = call?.tool_name === "apply_patch" || /^\s*\*\*\* Begin Patch/.test(command);
  const paths = [input.file_path, input.filePath, input.notebook_path, input.path, input.glob, input.include, ...patchFiles(input.patchText), ...patchFiles(command)];
  if (paths.some((p) => typeof p === "string" && SECRET_FILE.test(p.replace(/\\/g, "/")))) return SECRET_MESSAGE;
  if (!command || isPatch) return null;
  const run = withoutProse(command);
  if (SECRET_FILE.test(run)) return SECRET_MESSAGE;
  return COMMANDS.find(([pattern]) => pattern.test(run))?.[1] ?? null;
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  let text = "";
  for await (const chunk of process.stdin) text += chunk;
  let reason = null;
  try {
    reason = refusal(JSON.parse(text));
  } catch (err) {
    reason = `the guard could not read this call (${err.message}).`;
  }
  if (reason) {
    console.error(`Blocked: ${reason}`);
    process.exitCode = 2;
  }
}
