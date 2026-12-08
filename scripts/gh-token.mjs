#!/usr/bin/env node
/**
 * Print the token of the GitHub account this checkout uses (`git config agentic.githubAccount`,
 * else `project.githubAccount` — `lib/gh-account.mjs`), for
 * `.envrc` to export as GH_TOKEN. Prints nothing — and still exits 0 — when there is none,
 * explaining why on stderr, so `gh` falls back to the globally active account.
 */
import { GITHUB_ACCOUNT } from "./lib/project-config.mjs";
import { resolveGhToken, resolveGithubAccount } from "./lib/gh-account.mjs";

const chosen = resolveGithubAccount(GITHUB_ACCOUNT);
const { token, hint } = chosen.account ? resolveGhToken(chosen.account) : { token: null, hint: chosen.hint };
if (token) process.stdout.write(token);
else if (hint) console.error(hint);
