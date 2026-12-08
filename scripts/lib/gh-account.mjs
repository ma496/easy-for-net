/**
 * Which GitHub account `gh` acts as in this checkout.
 *
 * `gh` has no per-repository account: it follows whichever account `gh auth switch` made
 * active, globally. What it does honour, on every OS, is `GH_TOKEN` in the environment, and
 * `gh auth token --user <login>` reads a logged-in account's token out of the OS keyring
 * (Windows Credential Manager, the macOS Keychain). So the checkout names the account, and
 * whatever starts a shell here — the SessionStart hook for Claude Code, `.envrc` for direnv —
 * exports that account's token as `GH_TOKEN`. The globally active account is never touched.
 *
 * The account is each developer's own choice, so it is read from git config first —
 * `git config agentic.githubAccount <login>` in a clone (or `--global`, or an `includeIf`
 * block covering a folder of clones), which git never commits — and only then from the shared
 * `project.githubAccount` in agentic.config.json, a default for everyone (a team bot account,
 * say) that is normally null. With neither, nothing is exported.
 *
 * Nothing here ever fails: an unset account, a missing `gh` or an account not logged in on
 * this machine resolve to no token, and `gh` simply keeps using the global account.
 */
import { spawnSync } from "node:child_process";
import { dirname, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { hasExecutable, runSync } from "./proc.mjs";

const ROOT = resolve(dirname(fileURLToPath(import.meta.url)), "..", "..");

/** The git config key a developer sets to choose their own account for this checkout. */
export const GIT_CONFIG_KEY = "agentic.githubAccount";

/** A GitHub login: alphanumerics and single inner hyphens, at most 39 characters. */
export const GITHUB_LOGIN = /^[A-Za-z0-9](?:[A-Za-z0-9]|-(?=[A-Za-z0-9])){0,38}$/;

/** What a gh token looks like (`gho_…`, `ghp_…`, `github_pat_…`) — anything else is not exported. */
const TOKEN = /^[A-Za-z0-9_]+$/;

/** `git config --get agentic.githubAccount`, from every scope git reads (local, global, includeIf). */
function gitConfigAccount() {
  const res = spawnSync("git", ["-C", ROOT, "config", "--get", GIT_CONFIG_KEY], {
    encoding: "utf8",
    windowsHide: true,
    timeout: 10_000,
  });
  return res.status === 0 ? String(res.stdout ?? "").trim() || null : null;
}

/**
 * The account `gh` should act as here, and where that came from: the developer's git config,
 * else the shared `project.githubAccount`, else none (gh keeps the global account).
 * @returns {{ account: string | null, source: string | null, hint: string | null }}
 */
export function resolveGithubAccount(shared, readGitConfig = gitConfigAccount) {
  const own = readGitConfig();
  if (own) {
    if (!GITHUB_LOGIN.test(own)) {
      return {
        account: null,
        source: null,
        hint: `git config ${GIT_CONFIG_KEY} is ${JSON.stringify(own)}, which is not a GitHub login, so gh uses the globally active account.`,
      };
    }
    return { account: own, source: `git config ${GIT_CONFIG_KEY}`, hint: null };
  }
  if (shared) return { account: shared, source: "project.githubAccount", hint: null };
  return { account: null, source: null, hint: null };
}

/**
 * Runs `gh auth token --user <account>`, ignoring any token already in the environment.
 * `account` has passed GITHUB_LOGIN, so it is safe on the Windows shell `runSync` uses.
 */
function ghAuthToken(account) {
  if (!hasExecutable("gh")) return { status: 1, stdout: "", error: { code: "ENOENT" } };
  const env = { ...process.env };
  // With either set, gh reports the environment's token, not the keyring's.
  delete env.GH_TOKEN;
  delete env.GITHUB_TOKEN;
  return runSync("gh", ["auth", "token", "--user", account, "--hostname", "github.com"], {
    encoding: "utf8",
    env,
    windowsHide: true,
    timeout: 15_000,
  });
}

/**
 * The token of `account`, or why there is none.
 * @returns {{ token: string | null, hint: string | null }}
 */
export function resolveGhToken(account, run = ghAuthToken) {
  if (!account || !GITHUB_LOGIN.test(account)) return { token: null, hint: null };
  const res = run(account);
  if (res.error?.code === "ENOENT") {
    return { token: null, hint: `gh is not installed, so it cannot act as ${account} (project.githubAccount).` };
  }
  const token = String(res.stdout ?? "").trim();
  if (/unknown flag:? --user/i.test(String(res.stderr ?? ""))) {
    return {
      token: null,
      hint: "this gh is too old to hold several accounts (`gh auth token --user` needs gh 2.40 or later), so it uses the globally active account. Upgrade gh.",
    };
  }
  if (res.status !== 0 || !TOKEN.test(token)) {
    return {
      token: null,
      hint: `gh has no login for ${account} on this machine, so it uses the globally active account. Run \`gh auth login\` and sign in as ${account}, or choose another account for this clone with \`git config ${GIT_CONFIG_KEY} <login>\`.`,
    };
  }
  return { token, hint: null };
}
