#!/usr/bin/env node
/**
 * `pnpm agent codex|opencode [args…]`: start Codex or OpenCode with `GH_TOKEN` set to the token
 * of the GitHub account this checkout chose (`lib/agent-launch.mjs`), its terminal inherited, and
 * exit with its exit code. When no account is chosen, or it is not signed in to `gh` here, it says
 * so and starts the harness anyway, on the globally active account.
 */
import { agentLaunch } from "./lib/agent-launch.mjs";
import { resolveGhToken, resolveGithubAccount } from "./lib/gh-account.mjs";
import { spawnPortable, scriptArgs } from "./lib/proc.mjs";
import { ENABLED_HARNESSES, GITHUB_ACCOUNT } from "./lib/project-config.mjs";

const plan = agentLaunch(scriptArgs(), {
  env: process.env,
  account: resolveGithubAccount(GITHUB_ACCOUNT),
  token: resolveGhToken,
  windows: process.platform === "win32",
  enabled: ENABLED_HARNESSES,
});
if ("error" in plan) {
  console.error(plan.error);
  process.exit(1);
}
if (plan.notice) console.error(plan.notice);

const child = spawnPortable(plan.harness, plan.args, { stdio: "inherit", env: plan.env });
child.on("error", (err) => {
  console.error(`Could not start ${plan.harness}: ${err.message}. Is it installed and on the PATH?`);
  process.exit(1);
});
child.on("exit", (code, signal) => process.exit(code ?? (signal ? 1 : 0)));
