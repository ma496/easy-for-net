#!/usr/bin/env node
/**
 * Links `.claude/skills` to `.agents/skills`, the one folder skills live in. Codex and OpenCode read
 * `.agents/skills` themselves; Claude Code reads only `.claude/skills`. The link is git-ignored and
 * made on each machine, because git on Windows checks a committed symlink out as a text file: there it
 * is a junction, which needs no administrator rights.
 *
 * Run by `pnpm install`, `pnpm dev`, a Claude Code session's start and the project generator. Quiet
 * when there is nothing to do; never deletes a real folder that holds anything.
 */
import { lstatSync, mkdirSync, readdirSync, realpathSync, rmdirSync, symlinkSync, unlinkSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";

/** @returns {"linked" | "kept"} throws when a real folder is in the way */
export function linkSkills(root) {
  const target = join(root, ".agents", "skills");
  const link = join(root, ".claude", "skills");
  const found = lstatSync(link, { throwIfNoEntry: false });
  if (found?.isSymbolicLink()) {
    try {
      if (realpathSync(link) === realpathSync(target)) return "kept";
    } catch {
      // A link to nowhere is replaced.
    }
    unlinkSync(link);
  } else if (found) {
    if (!found.isDirectory() || readdirSync(link).length > 0) {
      throw new Error(".claude/skills is a real folder. Move what it holds to .agents/skills, delete it, then run pnpm skills:link.");
    }
    rmdirSync(link);
  }
  mkdirSync(dirname(link), { recursive: true });
  if (process.platform === "win32") symlinkSync(target, link, "junction");
  else symlinkSync(join("..", ".agents", "skills"), link, "dir");
  return "linked";
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  try {
    if (linkSkills(resolve(dirname(fileURLToPath(import.meta.url)), "..")) === "linked") console.log("Linked .claude/skills to .agents/skills.");
  } catch (err) {
    console.error(err.message);
    process.exitCode = 1;
  }
}
