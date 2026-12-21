import { strict as assert } from "node:assert";
import { test } from "node:test";
import { agentLaunch, shellTokenHook } from "../lib/agent-launch.mjs";

const TOKEN = "gho_" + "x".repeat(36);
const chosen = { account: "octo", source: "git config agentic.githubAccount", hint: null };
const none = { account: null, source: null, hint: null };
const signedIn = () => ({ token: TOKEN, hint: null });
const notSignedIn = (a) => ({ token: null, hint: `gh has no login for ${a} on this machine` });

test("the harness and its own arguments, unchanged", () => {
  const plan = agentLaunch(["codex", "exec", "--json", "say hi"], { env: {}, account: chosen, token: signedIn });
  assert.equal(plan.harness, "codex");
  assert.deepEqual(plan.args, ["exec", "--json", "say hi"]);
});

test("an unknown or missing harness is refused with the usage", () => {
  for (const args of [[], ["claude"], ["--help"], ["codexx"]]) {
    const plan = agentLaunch(args, { env: {}, account: chosen, token: signedIn });
    assert.match(plan.error, /^Usage: pnpm agent <codex\|opencode>/);
  }
});

test("a harness this project does not enable is refused, saying how to enable it, before any token is read", () => {
  let asked = false;
  const token = () => ((asked = true), signedIn());
  for (const [harness, enabled] of [["codex", ["opencode"]], ["opencode", ["codex"]], ["codex", []]]) {
    const plan = agentLaunch([harness], { env: {}, account: chosen, token, enabled });
    assert.match(plan.error, new RegExp(`${harness} is not enabled.*pnpm agents:enable ${harness}`));
  }
  assert.equal(asked, false);
  assert.equal(agentLaunch(["opencode"], { env: {}, account: chosen, token: signedIn, enabled: ["opencode"] }).harness, "opencode");
});

test("the chosen account's token goes in the child's environment only, never in argv or the notice", () => {
  const env = { PATH: "/bin", GITHUB_TOKEN: "ghp_other" };
  const plan = agentLaunch(["opencode", "--model", "m"], { env, account: chosen, token: signedIn });
  assert.equal(plan.env.GH_TOKEN, TOKEN);
  assert.equal(plan.env.PATH, "/bin");
  assert.equal(plan.env.GITHUB_TOKEN, undefined, "another token would compete with the chosen one");
  assert.equal(env.GH_TOKEN, undefined, "the launcher's own environment is untouched");
  assert.ok(!plan.args.join(" ").includes(TOKEN));
  assert.ok(!plan.notice.includes(TOKEN));
  assert.match(plan.notice, /acts as octo \(git config agentic\.githubAccount\)/);
});

test("no account chosen: starts with the environment as it is, and says so", () => {
  const plain = agentLaunch(["codex"], { env: { A: "1" }, account: none, token: signedIn });
  assert.deepEqual(plain.env, { A: "1" });
  assert.match(plain.notice, /^gh: no account chosen for this checkout \(git config agentic\.githubAccount <login>\), so codex acts as the globally active account\.$/);
  const bad = agentLaunch(["codex"], { env: {}, account: { ...none, hint: "git config agentic.githubAccount is \"a b\"" }, token: signedIn });
  assert.match(bad.notice, /^gh: git config agentic\.githubAccount/);
  assert.equal(bad.env.GH_TOKEN, undefined);
});

test("an account not signed in here: says so and starts anyway, with no token", () => {
  const plan = agentLaunch(["opencode"], { env: { GH_TOKEN: "kept" }, account: chosen, token: notSignedIn });
  assert.equal(plan.harness, "opencode");
  assert.equal(plan.env.GH_TOKEN, "kept", "an environment's own token is left as it was");
  assert.match(plan.notice, /no login for octo.*Starting opencode anyway/);
});

test("the OpenCode shell hook resolves the token once and puts it in each shell's environment only", () => {
  let calls = 0;
  const hook = shellTokenHook(() => {
    calls += 1;
    return "gho_secret";
  });
  const a = { command: "gh api user", env: { PATH: "/bin" } };
  const b = { command: "ls" };
  assert.equal(hook(a), undefined);
  hook(b);
  assert.equal(calls, 1);
  assert.equal(a.env.GH_TOKEN, "gho_secret");
  assert.equal(a.env.PATH, "/bin");
  assert.equal(b.env.GH_TOKEN, "gho_secret");
  assert.equal(a.command, "gh api user");
});

test("the OpenCode shell hook leaves the environment alone with no token, or when resolving throws", () => {
  for (const resolve of [() => null, () => "", () => { throw new Error("gh missing"); }]) {
    let calls = 0;
    const hook = shellTokenHook(() => {
      calls += 1;
      return resolve();
    });
    const e = { env: { GH_TOKEN: "from-parent" } };
    hook(e);
    hook({ env: {} });
    assert.equal(e.env.GH_TOKEN, "from-parent");
    assert.equal(calls, 1);
  }
});

test("on Windows an argument cmd.exe would expand or split is refused before anything starts", () => {
  for (const arg of ["say %GH_TOKEN%", 'a " & calc & "']) {
    const plan = agentLaunch(["codex", "exec", arg], { env: {}, account: chosen, token: signedIn, windows: true });
    assert.match(plan.error, /on Windows an argument may not contain % or "/);
    assert.ok(!plan.error.includes(TOKEN));
  }
  const fine = agentLaunch(["codex", "exec", "fix it & test | more"], { env: {}, account: chosen, token: signedIn, windows: true });
  assert.deepEqual(fine.args, ["exec", "fix it & test | more"]);
  const posix = agentLaunch(["codex", "exec", "100% done"], { env: {}, account: chosen, token: signedIn });
  assert.deepEqual(posix.args, ["exec", "100% done"], "elsewhere argv is passed straight through");
});
