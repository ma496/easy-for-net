import { strict as assert } from "node:assert";
import { test } from "node:test";
import { GIT_CONFIG_KEY, GITHUB_LOGIN, resolveGhToken, resolveGithubAccount } from "../lib/gh-account.mjs";
import { config, validateConfig } from "../lib/project-config.mjs";

const valid = () => structuredClone(config);

test("project.githubAccount is a GitHub login or null", () => {
  for (const ok of [null, undefined, "octocat", "a-b-c", "x".repeat(39)]) {
    const cfg = valid();
    cfg.project.githubAccount = ok;
    assert.deepEqual(validateConfig(cfg), [], String(ok));
  }
  for (const bad of ["", "-lead", "trail-", "two--hyphens", "x".repeat(40), "a b", "a;rm -rf /", 42]) {
    const cfg = valid();
    cfg.project.githubAccount = bad;
    assert.match(validateConfig(cfg).join("\n"), /project\.githubAccount must be a GitHub login or null/, String(bad));
  }
});

test("no account, or one that is not a login, never runs gh", () => {
  const run = () => assert.fail("gh must not run");
  assert.deepEqual(resolveGhToken(null, run), { token: null, hint: null });
  assert.deepEqual(resolveGhToken("a&calc", run), { token: null, hint: null });
  assert.equal(GITHUB_LOGIN.test("a&calc"), false);
});

test("a logged-in account resolves to its token, asked for by name", () => {
  let asked;
  const run = (account) => ((asked = account), { status: 0, stdout: "gho_abc123\n" });
  assert.deepEqual(resolveGhToken("octocat", run), { token: "gho_abc123", hint: null });
  assert.equal(asked, "octocat");
});

test("gh missing, or the account not logged in here, gives no token and says how to fix it", () => {
  const missing = resolveGhToken("octocat", () => ({ status: null, stdout: "", error: { code: "ENOENT" } }));
  assert.equal(missing.token, null);
  assert.match(missing.hint, /gh is not installed/);
  // The account may come from git config, so the hint must not blame the shared setting.
  assert.doesNotMatch(missing.hint, /project\.githubAccount/);

  const notLoggedIn = resolveGhToken("octocat", () => ({ status: 1, stdout: "", stderr: "no account found" }));
  assert.equal(notLoggedIn.token, null);
  assert.match(notLoggedIn.hint, /gh auth login.*octocat/);
});

test("output that is not a token is never exported", () => {
  for (const stdout of ["gho_abc\nexport EVIL=1", "$(touch x)", "tok en", ""]) {
    assert.equal(resolveGhToken("octocat", () => ({ status: 0, stdout })).token, null, JSON.stringify(stdout));
  }
});


test("each developer's git config chooses the account, ahead of the shared default", () => {
  assert.equal(GIT_CONFIG_KEY, "agentic.githubAccount");
  assert.deepEqual(resolveGithubAccount("team-bot", () => "alice"), {
    account: "alice",
    source: "git config agentic.githubAccount",
    hint: null,
  });
  assert.deepEqual(resolveGithubAccount(null, () => "alice").account, "alice");
});

test("without git config the shared default applies, and with neither nothing is chosen", () => {
  assert.deepEqual(resolveGithubAccount("team-bot", () => null), { account: "team-bot", source: "project.githubAccount", hint: null });
  assert.deepEqual(resolveGithubAccount(null, () => null), { account: null, source: null, hint: null });
});

test("a git config value that is not a login is refused, not passed to gh", () => {
  const res = resolveGithubAccount("team-bot", () => "a&calc");
  assert.equal(res.account, null);
  assert.match(res.hint, /not a GitHub login/);
});

test("a gh too old for several accounts says so instead of claiming no login", () => {
  const res = resolveGhToken("octocat", () => ({ status: 1, stdout: "", stderr: "unknown flag: --user" }));
  assert.equal(res.token, null);
  assert.match(res.hint, /2\.40/);
});
