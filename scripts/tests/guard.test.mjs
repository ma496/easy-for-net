import { strict as assert } from "node:assert";
import { spawnSync } from "node:child_process";
import { join } from "node:path";
import { test } from "node:test";
import { refusal } from "../guard.mjs";
import { REPO_ROOT } from "../lib/project-config.mjs";

const shell = (command) => refusal({ tool_name: "Bash", tool_input: { command } });

// Every rule has a case it refuses and a neighbour it allows: a rule that blocks ordinary work is as
// broken as one that blocks nothing.
const CASES = [
  ["cat .env", "cat .env.example"],
  ["cp ./.env.production /tmp", "cp .env.docker.example /tmp"],
  ["source .env && pnpm dev", "cat .envrc && node -e 'process.env.PORT'"],
  ["cat src/backend/Source/appsettings.Development.json", "cat src/backend/Source/appsettings.json"],
  ["git push --force", "git push -u origin feat/force-field"],
  ["git push origin -f main", "git push origin fix-f"],
  ["git push --force-with-lease", "git push --follow-tags"],
  ["git push origin +main", "git push origin main"],
  ["git reset --hard HEAD~1", "git reset --soft HEAD~1"],
  ["git -C ../x --no-pager reset --hard", "git -C ../x status"],
  ["git clean -fd", "git clean -n"],
  ["git checkout -- .", "git checkout -- src/a.ts"],
  ["git restore .", "git restore ./src/a.ts"],
  ["git checkout . && ls", "git checkout -b feat/x"],
  ["git stash clear", "git stash pop"],
  ["dotnet ef database drop -f", "dotnet ef database update"],
  ['psql -c "DROP TABLE users"', 'psql -c "select 1"'],
  ["docker compose down -v", "docker compose down"],
  ["docker volume rm pg", "docker volume ls"],
  ["pnpm deploy:vps --host 1.2.3.4", "cat scripts/deploy-vps.mjs"],
  ["bash <<EOF\ngit reset --hard\nEOF", "cat > notes.md <<'EOF'\ngit reset --hard\nEOF"],
  ["git commit -m 'x' && git reset --hard", "git commit -m 'Explain git reset --hard'"],
  ["grep -r foo . ; git clean -fdx", "grep -rn 'git clean -fdx' docs"],
];

for (const [blocked, allowed] of CASES) {
  test(`refuses ${JSON.stringify(blocked)}, allows ${JSON.stringify(allowed)}`, () => {
    assert.ok(shell(blocked), blocked);
    assert.equal(shell(allowed), null, allowed);
  });
}

test("secret files are refused whichever agent's field names them", () => {
  for (const tool_input of [{ file_path: "/repo/.env" }, { filePath: ".env.local" }, { path: "D:\\repo\\.env" }, { glob: ".env*" }, { patchText: "*** Update File: .env\n" }]) {
    assert.ok(refusal({ tool_name: "x", tool_input }), JSON.stringify(tool_input));
  }
  assert.equal(refusal({ tool_name: "Read", tool_input: { file_path: "/repo/.env.example" } }), null);
});

test("Codex's apply_patch is judged by the files it names, not by its text", () => {
  const patch = (file) => ({ tool_name: "apply_patch", tool_input: { command: `*** Begin Patch\n*** Add File: ${file}\n+git reset --hard\n*** End Patch` } });
  assert.equal(refusal(patch("docs/git.md")), null);
  assert.ok(refusal(patch(".env")));
});

test("as a hook: exit 2 with the reason, exit 0 in silence, and exit 2 when the call cannot be read", () => {
  const run = (input) => spawnSync(process.execPath, [join(REPO_ROOT, "scripts", "guard.mjs")], { input, encoding: "utf8" });
  const blocked = run(JSON.stringify({ tool_name: "Bash", tool_input: { command: "git reset --hard" } }));
  assert.equal(blocked.status, 2);
  assert.match(blocked.stderr, /^Blocked: git reset --hard/);
  const allowed = run(JSON.stringify({ tool_name: "Bash", tool_input: { command: "ls" } }));
  assert.deepEqual([allowed.status, allowed.stderr], [0, ""]);
  assert.equal(run("not json").status, 2);
});
