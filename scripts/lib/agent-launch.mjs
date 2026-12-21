/**
 * `pnpm agent codex|opencode [args…]`: start another agent harness as the GitHub account this
 * checkout chose (`git config agentic.githubAccount`, else `project.githubAccount`).
 *
 * Claude Code gets the account's token through its SessionStart hook and `$CLAUDE_ENV_FILE`;
 * Codex has no such hook, so the token is put in the harness's own environment before it starts,
 * the way direnv's `.envrc` does for a terminal. OpenCode's plugin also sets it for each shell it
 * starts, so a plain `opencode` works too. The token is only ever in the child's environment:
 * never in argv, never printed.
 */
export const HARNESSES = ["codex", "opencode"];

/**
 * What to start, with what environment, and what to say first.
 *
 * @param {string[]} args  the script's arguments: the harness, then its own arguments
 * @param {{ env: object, account: { account: string|null, source: string|null, hint: string|null },
 *           token: (account: string) => { token: string|null, hint: string|null }, windows?: boolean,
 *           enabled?: string[] }} deps  enabled: the harnesses this project enables (`harnesses.enabled`)
 * @returns {{ error: string } | { harness: string, args: string[], env: object, notice: string }}
 */
export function agentLaunch(args, { env, account, token, windows = false, enabled = HARNESSES }) {
  const [harness, ...rest] = args;
  if (!HARNESSES.includes(harness)) {
    return { error: `Usage: pnpm agent <${HARNESSES.join("|")}> [its arguments]. Claude Code needs no launcher: its SessionStart hook sets the account.` };
  }
  // A harness that is off has no copy of the agentic layer here: no guards, skills or agents.
  if (!enabled.includes(harness)) {
    return { error: `pnpm agent: ${harness} is not enabled in this project, so it would start with none of its guards, skills or agents. Run pnpm agents:enable ${harness} first, then commit what it writes.` };
  }
  // On Windows the harness is a .cmd shim started through cmd.exe, which expands %VAR% (so
  // "%GH_TOKEN%" would put the token in argv) and does not honour \" inside quotes.
  if (windows && rest.some((a) => /[%"]/.test(a))) {
    return { error: `pnpm agent: on Windows an argument may not contain % or ", since cmd.exe would expand or split it. Start ${harness} itself for such an argument.` };
  }
  const childEnv = { ...env };
  if (!account.account) {
    // Nothing chosen: gh acts as the globally active account, as it would in a plain terminal.
    const notice = account.hint ?? `no account chosen for this checkout (git config agentic.githubAccount <login>), so ${harness} acts as the globally active account.`;
    return { harness, args: rest, env: childEnv, notice: `gh: ${notice}` };
  }
  const resolved = token(account.account);
  if (!resolved.token) return { harness, args: rest, env: childEnv, notice: `gh: ${resolved.hint ?? `no token for ${account.account}.`} Starting ${harness} anyway.` };
  childEnv.GH_TOKEN = resolved.token;
  // Another token in the environment would win over GH_TOKEN for some tools; the chosen account is the one meant.
  delete childEnv.GITHUB_TOKEN;
  return { harness, args: rest, env: childEnv, notice: `gh: ${harness} acts as ${account.account} (${account.source}).` };
}

/**
 * OpenCode's `shell` `create.before` hook: puts the chosen account's token in the environment of
 * every shell the session starts. `resolve` (the account's token, or null) runs once, on the first
 * shell, and never again; one that throws counts as no token, since a shell must start regardless.
 * The token is written to the event's environment only, never returned or logged.
 *
 * @param {() => string | null} resolve
 * @returns {(event: { env?: object }) => void}
 */
export function shellTokenHook(resolve) {
  let token;
  return (event) => {
    if (token === undefined) {
      try {
        token = resolve() || null;
      } catch {
        token = null;
      }
    }
    if (!token || !event || typeof event !== "object") return;
    if (!event.env || typeof event.env !== "object") event.env = {};
    event.env.GH_TOKEN = token;
  };
}
