#!/usr/bin/env node
/**
 * SessionStart hook: make `gh` act as the account this developer chose for this checkout
 * (`git config agentic.githubAccount`, else the shared `project.githubAccount`), whatever
 * account `gh auth switch` made active globally. With neither set it does nothing.
 *
 * It appends `export GH_TOKEN=…` to `$CLAUDE_ENV_FILE`, which Claude Code applies to every
 * shell command of the session — `gh` itself, and `pnpm pr`, which starts
 * it from Node. The token is never printed. stdout is added to the session context.
 * Never fails the session.
 */
import { appendFileSync } from "node:fs";

try {
  const { GITHUB_ACCOUNT } = await import("../../scripts/lib/project-config.mjs");
  const { resolveGhToken, resolveGithubAccount } = await import("../../scripts/lib/gh-account.mjs");
  const { account, source, hint: accountHint } = resolveGithubAccount(GITHUB_ACCOUNT);
  if (account) {
    const { token, hint } = resolveGhToken(account);
    const envFile = process.env.CLAUDE_ENV_FILE;
    if (token && envFile) {
      appendFileSync(envFile, `export GH_TOKEN=${token}\n`);
      console.log(`gh: acting as ${account} in this session (${source}), whatever account is active globally.`);
    } else if (hint) {
      console.log(`gh: ${hint}`);
    }
  } else if (accountHint) {
    console.log(`gh: ${accountHint}`);
  }
} catch {
  // A missing token only means gh uses the global account; the session must start regardless.
}
process.exit(0);
