#!/usr/bin/env node
/**
 * Tests for the .claude/ hooks. Run: node .claude/hooks/hook-tests.mjs (or `pnpm gate`).
 *
 * Hooks fail closed and run on every tool call, so a broken one either blocks all work
 * or silently stops guarding. Both failure modes are invisible without this.
 *
 * Every rule in guard-bash.mjs has a block case AND a neighbouring allow case. The allow
 * cases are the point: a guard that blocks everything is as useless as one that blocks
 * nothing, and over-broad regexes are how these rules actually rot.
 */
import { spawnSync } from "node:child_process";
import { fileURLToPath, pathToFileURL } from "node:url";
import { basename, dirname, join, win32 } from "node:path";
import { mkdirSync, mkdtempSync, readFileSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";

/**
 * What Claude Code makes of a hook's exit: 0 lets the call through, 2 refuses it, and any
 * other status is a broken hook that Claude Code reports and then *ignores*. Counting that
 * third case as a block is how a guard that had stopped guarding passed here.
 */
const verdict = (res) => (res.status === 0 ? "allow" : res.status === 2 ? "block" : `crash (exit ${res.status})`);

const HOOKS_DIR = dirname(fileURLToPath(import.meta.url));
const HOOK = join(HOOKS_DIR, "guard-bash.mjs");
const CONVENTIONS = join(HOOKS_DIR, "project-conventions.mjs");
const PATHS_GUARD = join(HOOKS_DIR, "guard-protected-paths.mjs");

// Assembled at runtime so this file can be read, grepped, and edited by an agent whose
// own Bash calls are screened by the very guard under test.
const DESTRUCTIVE = ["docker", "compose", "down", "-v"].join(" ");
const MERGE = "mer" + "ge";
const DOTENV = ".env";
const DEV_SETTINGS = ["appsettings", "Development", "json"].join(".");
const BS = "\\"; // one backslash, for Windows-shaped paths

const cases = [
  // --- heredoc handling: documenting a command is not running it ---------------
  { label: "real destructive compose command", command: DESTRUCTIVE, expect: "block" },
  {
    label: "heredoc that only documents it",
    command: `cat > doc.md <<'EOF'\nNever run ${DESTRUCTIVE} here.\nEOF`,
    expect: "allow",
  },
  {
    label: "heredoc body, then the real command after",
    command: `cat > doc.md <<'EOF'\nharmless text\nEOF\n${DESTRUCTIVE}`,
    expect: "block",
  },
  { label: "quoted python heredoc with docs", command: `python3 - <<'PY'\n# ${DESTRUCTIVE}\nPY`, expect: "allow" },

  // --- a patch through the shell: only an inline one, whose files the path guard reads ---
  { label: "shell patch read from a file", command: 'apply_patch "$(cat p.txt)"', expect: "block" },
  { label: "shell patch from stdin", command: "apply_patch < p.txt", expect: "block" },
  { label: "shell patch through a pipe", command: "cat p.txt | apply_patch", expect: "block" },
  {
    label: "shell patch written inline",
    command: "apply_patch <<'EOF'\n*** Begin Patch\n*** Add File: notes/a.txt\n+x\n*** End Patch\nEOF",
    expect: "allow",
  },
  { label: "searching for apply_patch", command: "grep -rn apply_patch scripts", expect: "allow" },
  { label: "a file named like it", command: "cat docs/apply_patch.md", expect: "allow" },
  { label: "shell patch through sh -c", command: "sh -c 'apply_patch \"$(cat p.txt)\"'", expect: "block" },
  { label: "shell patch by its full path", command: "~/.codex/bin/apply_patch < p.txt", expect: "block" },
  { label: "shell patch through xargs", command: "cat p.txt | xargs -0 apply_patch", expect: "block" },
  { label: "shell patch, a marker echoed first", command: 'echo "*** Begin Patch"; apply_patch < p.txt', expect: "block" },
  { label: "shell patch, a marker in a comment", command: "apply_patch < p.txt # *** Begin Patch", expect: "block" },
  { label: "shell patch inside an if", command: "if true; then apply_patch < p.txt; fi", expect: "block" },
  { label: "shell patch through bash -lc", command: 'bash -lc "apply_patch < p.txt"', expect: "block" },
  { label: "shell patch through timeout", command: "cat p.txt | timeout 5 apply_patch", expect: "block" },
  { label: "shell patch after an assignment", command: "FOO=1 apply_patch < p.txt", expect: "block" },
  { label: "shell patch through xargs -a", command: "xargs -a p.txt -0 apply_patch", expect: "block" },
  {
    label: "inline patch, then something else",
    command: "apply_patch <<'EOF'\n*** Begin Patch\n*** Add File: a.txt\n+x\n*** End Patch\nEOF\napply_patch < p.txt",
    expect: "block",
  },
  {
    label: "inline patch hiding a second command",
    command: "apply_patch <<'EOF'\n*** Begin Patch\n*** Add File: notes/a\n+x\n*** End Patch\nEOF\napply_patch < p.txt\nEOF",
    expect: "block",
  },
  {
    label: "inline patch, delimiter unquoted",
    command: "apply_patch <<EOF\n*** Begin Patch\n*** Add File: $(printf .en)v.local\n+x\n*** End Patch\nEOF",
    expect: "block",
  },
  {
    label: "inline patch, delimiter double-quoted",
    command: 'apply_patch <<"EOF"\n*** Begin Patch\n*** Add File: notes/a\n+x\n*** End Patch\nEOF',
    expect: "allow",
  },
  { label: "node running its tests", command: "node --test", expect: "allow" },
  { label: "shell patch single-quoted inline", command: "apply_patch '*** Begin Patch\n*** Add File: a.txt\n+x\n*** End Patch'", expect: "allow" },
  { label: "counting apply_patch with grep -c", command: "grep -c apply_patch notes.txt", expect: "allow" },
  { label: "shell patch by its alias", command: "applypatch < p.txt", expect: "block" },
  { label: "shell patch by codex's own flag", command: 'codex --codex-run-as-apply-patch "$(cat p.txt)"', expect: "block" },
  { label: "shell patch, the name quoted", command: '"apply_patch" < p.txt', expect: "block" },
  { label: "shell patch through eval", command: 'eval apply_patch "$(cat p)"', expect: "block" },
  { label: "a codex command of another kind", command: "codex --version", expect: "allow" },

  // --- a session no guard can see into: only one given something to run -----------
  { label: "an interactive bash", command: "bash", expect: "block" },
  { label: "an interactive login bash", command: "bash -il", expect: "block" },
  { label: "bash given a command", command: "bash -lc 'ls'", expect: "allow" },
  { label: "bash given a script", command: "bash scripts/x.sh", expect: "allow" },
  { label: "an interactive python", command: "python3", expect: "block" },
  { label: "python running a module", command: "python3 -m json.tool a.json", expect: "allow" },
  { label: "node asked its version", command: "node --version", expect: "allow" },
  { label: "a repl after a cd", command: "cd src && node", expect: "block" },
  { label: "an interactive psql", command: "psql -h localhost -U postgres app", expect: "block" },
  { label: "psql given a query", command: "psql -h localhost -U postgres app -c 'select 1'", expect: "allow" },
  { label: "psql reading a file", command: "psql app < schema.sql", expect: "allow" },
  { label: "a shell fed by a pipe", command: "cat x.sh | bash", expect: "allow" },
  { label: "a shell through env", command: "env bash", expect: "block" },
  { label: "a command through env", command: "env FOO=1 node scripts/x.mjs", expect: "allow" },
  { label: "a shell through exec", command: "exec bash", expect: "block" },
  { label: "a shell through sudo -u", command: "sudo -u postgres bash", expect: "block" },
  { label: "a query through sudo -u", command: "sudo -u postgres psql -c 'select 1'", expect: "allow" },
  { label: "psql via compose with a file", command: "docker compose -f docker-compose.yml exec postgres psql -U postgres", expect: "block" },
  { label: "a query via compose with a file", command: "docker compose -f docker-compose.yml exec postgres psql -U postgres -c 'select 1'", expect: "allow" },
  { label: "a shell under timeout", command: "timeout 600 bash", expect: "block" },
  { label: "a script under timeout", command: "timeout 600 bash scripts/x.sh", expect: "allow" },
  { label: "a shell under nice", command: "nice -n 5 bash", expect: "block" },
  { label: "a shell under stdbuf", command: "stdbuf -o0 bash", expect: "block" },
  { label: "a build under nice", command: "nice -n 5 dotnet build", expect: "allow" },
  { label: "asking where node is", command: "command -v node", expect: "allow" },
  { label: "node through command", command: "command node", expect: "block" },
  { label: "a shell in a new container", command: "docker run -it --rm alpine sh", expect: "block" },
  { label: "a command in a new container", command: "docker run --rm alpine ls /", expect: "allow" },
  { label: "a versioned python", command: "python3.12", expect: "block" },
  { label: "a versioned python running a script", command: "python3.12 scripts/x.py", expect: "allow" },
  { label: "an ipython", command: "ipython", expect: "block" },
  { label: "a shell in an empty environment", command: "env -i bash", expect: "block" },
  { label: "a script in an empty environment", command: "env -i bash scripts/x.sh", expect: "allow" },
  { label: "pgcli given a host", command: "pgcli -h localhost app", expect: "block" },
  { label: "pgcli asked its version", command: "pgcli --version", expect: "allow" },
  { label: "an image's own shell, interactive", command: "docker run -it -v x:/y alpine", expect: "block" },
  { label: "an image's own command, detached", command: "docker run -d --name db postgres", expect: "allow" },
  { label: "a shell reading /dev/stdin", command: "bash /dev/stdin", expect: "block" },
  { label: "python left open after a script", command: "python3 -i /dev/null", expect: "block" },
  { label: "psql reading a file from stdin", command: "psql -f - app", expect: "block" },
  { label: "psql reading a file", command: "psql -f schema.sql app", expect: "allow" },
  { label: "psql in a container", command: "docker compose exec postgres psql -U postgres", expect: "block" },
  { label: "a query in a container", command: "docker compose exec postgres psql -U postgres -c 'select 1'", expect: "allow" },
  { label: "a shell in a container", command: "docker exec -it pg bash", expect: "block" },
  { label: "a command in a container", command: "docker exec pg ls /var/lib", expect: "allow" },
  { label: "an interactive redis-cli", command: "redis-cli -p 6379", expect: "block" },
  { label: "redis-cli given a command", command: "redis-cli -p 6379 dbsize", expect: "allow" },
  { label: "an interactive sqlite3", command: "sqlite3 app.db", expect: "block" },
  { label: "sqlite3 given its SQL", command: "sqlite3 app.db 'select 1'", expect: "allow" },
  { label: "the F# REPL", command: "dotnet fsi", expect: "block" },
  { label: "an F# script", command: "dotnet fsi build.fsx", expect: "allow" },

  // --- secrets -----------------------------------------------------------------
  { label: "cat the live env file", command: `cat ${DOTENV}`, expect: "block" },
  { label: "grep a key out of the env file", command: `grep OPENAI_API_KEY ${DOTENV}`, expect: "block" },
  { label: "copy the env file elsewhere", command: `cp ${DOTENV} /tmp/x`, expect: "block" },
  { label: "env file via a pipe", command: `sed -n '1,5p' ${DOTENV} | head`, expect: "block" },
  { label: "env file in a subdirectory", command: `cat services/api/${DOTENV}`, expect: "block" },
  { label: "env.local is also secret", command: `cat ${DOTENV}.local`, expect: "block" },
  { label: "append to the env file", command: `echo K=v >> ${DOTENV}`, expect: "block" },
  { label: "the example template is shared", command: `cat ${DOTENV}.example`, expect: "allow" },
  { label: "the prod example is shared too", command: `cat ${DOTENV}.prod.example`, expect: "allow" },
  { label: "direnv's .envrc is not a dotenv file", command: `cat ${DOTENV}rc`, expect: "allow" },
  { label: "staging .envrc by name", command: `git add ${DOTENV}rc`, expect: "allow" },
  { label: ".envrc beside the env file still blocks", command: `cat ${DOTENV}rc ${DOTENV}`, expect: "block" },
  { label: "existence check reveals nothing", command: `ls -la ${DOTENV}`, expect: "allow" },
  { label: "documented bootstrap copy", command: `cp ${DOTENV}.example ${DOTENV}`, expect: "allow" },
  { label: "env file by a Windows path", command: `type D:${BS}repo${BS}${DOTENV}`, expect: "block" },
  { label: "env file via .\\ in PowerShell", command: `Get-Content .${BS}${DOTENV}`, expect: "block" },
  { label: "PowerShell reads the template", command: `Get-Content .${BS}${DOTENV}.example`, expect: "allow" },
  { label: "PowerShell existence check", command: `Test-Path ${DOTENV}`, expect: "allow" },
  { label: "PowerShell bootstrap copy", command: `Copy-Item ${DOTENV}.example ${DOTENV}`, expect: "allow" },
  { label: "PowerShell env variable is not the file", command: "$env:ASPNETCORE_ENVIRONMENT = 'Development'", expect: "allow" },
  { label: "reading per-env appsettings", command: `cat src/backend/Source/${DEV_SETTINGS}`, expect: "block" },
  { label: "per-env appsettings in PowerShell", command: `Get-Content src${BS}backend${BS}Source${BS}${DEV_SETTINGS}`, expect: "block" },
  { label: "base appsettings.json is shared", command: "cat src/backend/Source/appsettings.json", expect: "allow" },
  { label: "per-env appsettings existence check", command: `Test-Path src/backend/Source/${DEV_SETTINGS}`, expect: "allow" },
  // The template repository keeps each template under src/<template>/; the rules are path-agnostic.
  { label: "reading a template's per-env appsettings", command: `cat src/multi-tenant/backend/Source/${DEV_SETTINGS}`, expect: "block" },
  { label: "a template's base appsettings.json is shared", command: "cat src/user-facing/backend/Source/appsettings.json", expect: "allow" },
  // An exemption covers its own segment, not the whole line: a leading `ls` used to excuse
  // everything after it.
  { label: "ls, then cat the env file", command: `ls . && cat ${DOTENV}`, expect: "block" },
  { label: "test, then read per-env appsettings", command: `test -f x; cat src/backend/Source/${DEV_SETTINGS}`, expect: "block" },
  { label: "ls piped into a read of the env file", command: `ls | cat ${DOTENV}`, expect: "block" },
  { label: "two existence checks stay allowed", command: `ls ${DOTENV} && test -f ${DOTENV}`, expect: "allow" },
  { label: "ls of the env file, then unrelated work", command: `ls -la ${DOTENV}; pnpm build`, expect: "allow" },
  // An existence check is one only while nothing in it, or after it in the pipe, opens the file.
  { label: "ls running a read of the env file", command: `ls $(cat ${DOTENV})`, expect: "block" },
  { label: "ls running a read in backticks", command: `ls \`cat ${DOTENV}\``, expect: "block" },
  { label: "a quoted test of the env file's text", command: `[ "$(cat ${DOTENV})" ]`, expect: "block" },
  { label: "Test-Path running a read", command: `Test-Path (Get-Content ${DOTENV})`, expect: "block" },
  { label: "ls running a read of per-env appsettings", command: `ls $(cat ${DEV_SETTINGS})`, expect: "block" },
  { label: "ls running a read by a short name", command: "ls $(cat ENV~1)", expect: "block" },
  { label: "ls running a read of the template", command: `ls $(cat ${DOTENV}.example)`, expect: "allow" },
  { label: "existence check from the repository root", command: `test -f "$(git rev-parse --show-toplevel)/${DOTENV}"`, expect: "allow" },
  { label: "ls written over the env file", command: `ls > ${DOTENV}`, expect: "block" },
  { label: "existence check, its errors dropped", command: `ls ${DOTENV} 2>/dev/null`, expect: "allow" },
  { label: "ls feeding the env file to xargs", command: `ls ${DOTENV} | xargs cat`, expect: "block" },
  { label: "ls feeding it through a filter first", command: `ls ${DOTENV} | head -1 | xargs cat`, expect: "block" },
  { label: "ls feeding xargs, its errors joined", command: `ls ${DOTENV} 2>&1 | xargs cat`, expect: "block" },
  { label: "existence check, its errors joined", command: `ls ${DOTENV} 2>&1 | head -5`, expect: "allow" },
  { label: "a filter running xargs", command: `ls ${DOTENV} | head $(xargs cat)`, expect: "block" },
  { label: "a filter opening the names it gets", command: `stat --printf='%n' ${DOTENV} | sort --files0-from=-`, expect: "block" },
  { label: "a filter opening them, its option quoted", command: `ls ${DOTENV} | sort "--files0-from=-"`, expect: "block" },
  { label: "ls feeding xargs, its errors closed", command: `ls ${DOTENV} 2>&- | xargs cat`, expect: "block" },
  { label: "existence check, sorted", command: `ls ${DOTENV} | sort -r`, expect: "allow" },
  { label: "ls inside another command's substitution", command: `cat $(true; ls ${DOTENV})`, expect: "block" },
  { label: "ls in a group piped to xargs", command: `{ true; ls ${DOTENV}; } | xargs cat`, expect: "block" },
  { label: "ls in an if piped to xargs", command: `if true; then true; ls ${DOTENV}; fi | xargs cat`, expect: "block" },
  { label: "existence check, then a substitution", command: `ls ${DOTENV}; echo $(date)`, expect: "allow" },
  { label: "the last argument of a check, read", command: `test -f ${DOTENV} && cat $_`, expect: "block" },
  { label: "an apostrophe in a comment, then a read", command: `ls # don't\ncat ${DOTENV}`, expect: "block" },
  { label: "a PowerShell path ending in a backslash", command: `ls "C:${BS}"; cat ${DOTENV}; echo "x"`, expect: "block" },
  { label: "a folder ending in a backslash, then a read", command: `ls C:${BS}repo${BS}; cat ${DOTENV}`, expect: "block" },
  { label: "a folder ending in a backslash, then a check", command: `ls C:${BS}repo${BS} ; ls ${DOTENV}`, expect: "allow" },
  { label: "ls written over a partly quoted path", command: `ls > "$PWD"/${DOTENV}`, expect: "block" },
  { label: "existence check written to a file", command: `ls ${DOTENV} > "$PWD"/out.txt`, expect: "allow" },
  { label: "a read between mixed quotes", command: `Test-Path "$X'" (cat ${DOTENV}) '"'`, expect: "block" },
  { label: "stat with brackets in its format", command: `stat -c '%a (%U)' ${DOTENV}`, expect: "allow" },
  { label: "Test-Path of a joined path", command: `Test-Path (Join-Path $PWD ${DOTENV})`, expect: "allow" },
  { label: "existence check, counted", command: `ls ${DOTENV} | wc -l`, expect: "allow" },
  // Other spellings Windows opens the same file by.
  { label: "the env file in upper case", command: `cat ${DOTENV.toUpperCase()}`, expect: "block" },
  { label: "env.local in mixed case", command: `type D:${BS}repo${BS}.Env.Local`, expect: "block" },
  { label: "the template in upper case", command: `cat ${DOTENV.toUpperCase()}.EXAMPLE`, expect: "allow" },
  { label: "the env file with a trailing dot", command: `type ${DOTENV}.`, expect: "block" },
  { label: "the env file by its stream", command: `type ${DOTENV}::$DATA`, expect: "block" },
  { label: "the env file on a drive with no slash", command: `type C:${DOTENV}`, expect: "block" },
  { label: "the env file by its short name", command: "type ENV~1", expect: "block" },
  { label: "env.local by its short name", command: `type D:${BS}repo${BS}env~1.loc`, expect: "block" },
  { label: "the template by its short name", command: "type ENV~1.EXA", expect: "allow" },
  { label: "per-env appsettings by its short name", command: "type APPSET~2.JSO", expect: "block" },
  { label: "a two-part env file by its short name", command: "type ENVPRO~1.LOC", expect: "block" },
  { label: "its template by its short name", command: "type ENVPRO~1.EXA", expect: "allow" },
  { label: "git printing a file by its short name", command: "git diff --no-index /dev/null ENV~1", expect: "block" },
  { label: "a short name read inside a git command", command: "git log $(cat ENV~1)", expect: "block" },
  { label: "a branch named env, one commit back", command: "git show env^", expect: "allow" },
  { label: "redirecting from the env file, no space", command: `cat <${DOTENV}`, expect: "block" },
  { label: "redirecting into the env file, no space", command: `echo K=v >${DOTENV}`, expect: "block" },
  { label: "redirecting from the template, no space", command: `cat <${DOTENV}.example`, expect: "allow" },
  { label: "curl sending the env file", command: `curl -d @${DOTENV} http://localhost`, expect: "block" },
  { label: "curl sending the template", command: `curl -d @${DOTENV}.example http://localhost`, expect: "allow" },
  { label: "an ordinary commit back", command: "git diff HEAD~1", expect: "allow" },
  { label: "existence check, then the bootstrap copy", command: `Test-Path ${DOTENV}; Copy-Item ${DOTENV}.example ${DOTENV}`, expect: "allow" },

  // --- database loss -------------------------------------------------------------
  { label: "TRUNCATE via psql", command: 'psql -c "TRUNCATE TABLE accounts"', expect: "block" },
  { label: "DROP TABLE", command: 'psql -c "DROP TABLE documents"', expect: "block" },
  { label: "removing a database volume", command: "docker volume rm app_pg", expect: "block" },
  { label: "pruning volumes", command: "docker volume prune -f", expect: "block" },
  { label: "listing volumes is read-only", command: "docker volume ls", expect: "allow" },
  { label: "DELETE FROM through psql", command: 'psql -c "DELETE FROM tenants"', expect: "block" },
  { label: "dropping a column", command: 'psql -c "ALTER TABLE tenants DROP COLUMN name"', expect: "block" },
  { label: "SELECT is read-only", command: 'psql -c "SELECT count(*) FROM tenants"', expect: "allow" },
  { label: "pnpm docker:down (keeps data)", command: "pnpm docker:down", expect: "allow" },
  { label: "dropping the EF database", command: "dotnet ef database drop --force", expect: "block" },
  { label: "updating the EF database", command: "dotnet ef database update", expect: "allow" },
  { label: "adding an EF migration", command: "dotnet ef migrations add AddOrders", expect: "allow" },

  // --- destroying uncommitted work -----------------------------------------------
  { label: "git reset --hard", command: "git reset --hard origin/main", expect: "block" },
  { label: "git reset --soft keeps the tree", command: "git reset --soft HEAD~1", expect: "allow" },
  { label: "git clean -fd", command: "git clean -fd", expect: "block" },

  // --- staging and history --------------------------------------------------------
  { label: "git add -A", command: "git add -A", expect: "block" },
  { label: "git add with a glob", command: "git add *", expect: "block" },
  { label: "git add explicit path", command: "git add src/config.ts", expect: "allow" },
  { label: "git add a path with a wildcard", command: "git add src/*.ts", expect: "allow" },
  { label: "git push --force", command: "git push --force origin feat/x", expect: "block" },
  { label: "git push --force-with-lease", command: "git push --force-with-lease origin feat/x", expect: "block" },
  // Global options between `git` and its verb, bundled short flags, `+` refspecs, `--`.
  { label: "git -C reset --hard", command: "git -C . reset --hard", expect: "block" },
  { label: "git -C with a quoted path, reset --hard", command: 'git -C "my repo" reset --hard HEAD', expect: "block" },
  { label: "git -C reset --soft keeps the tree", command: "git -C . reset --soft HEAD~1", expect: "allow" },
  { label: "git --no-pager clean -fd", command: "git --no-pager clean -fd", expect: "block" },
  { label: "git -C status only reads", command: "git -C src status", expect: "allow" },
  { label: "bundled -uf is a force push", command: "git push -uf origin feat/x", expect: "block" },
  { label: "a + refspec is a force push", command: "git push origin +feat/x", expect: "block" },
  { label: "bundled -u alone is not force", command: "git push -u origin feat/fix-flags", expect: "allow" },
  { label: "git add -- .", command: "git add -- .", expect: "block" },
  { label: "git add -vA", command: "git add -vA", expect: "block" },
  { label: "git add ./", command: "git add ./", expect: "block" },
  { label: "git add -- one path", command: "git add -- src/app.ts", expect: "allow" },
  { label: "git add -p one path", command: "git add -p src/app.ts", expect: "allow" },
  { label: "git -c k=v add -A", command: "git -c core.autocrlf=false add -A", expect: "block" },

  // --- nothing lands on main except through a PR ------------------------------------
  { label: "refspec push to main", command: "git push origin HEAD:main", expect: "block" },
  { label: "branch pushed onto main", command: "git push origin feat/x:main", expect: "block" },
  { label: "fully-qualified refspec to main", command: "git push origin HEAD:refs/heads/main", expect: "block" },
  { label: "pushing the main ref", command: "git push origin main", expect: "block" },
  { label: "normal feature-branch push", command: "git push -u origin feat/x", expect: "allow" },
  { label: "PowerShell refspec push to main", command: "git push origin HEAD:main; Write-Host done", expect: "block" },
  { label: "branch merely named like main", command: "git push -u origin feat/main-nav", expect: "allow" },
  { label: "pushing the shared develop branch", command: "git push origin HEAD:develop", expect: "block" },
  { label: "branch merely named like develop", command: "git push -u origin feat/develop-docs", expect: "allow" },
  { label: "git -C . push to main by refspec", command: "git -C . push origin HEAD:main", expect: "block" },
  { label: "a push option's value is not a refspec", command: "git push -o main origin feat/x", expect: "allow" },

  // --- merging is the owner's, always -------------------------------------------------
  { label: `git ${MERGE}`, command: `git ${MERGE} feat/x`, expect: "block" },
  { label: `git ${MERGE} --abort is recovery`, command: `git ${MERGE} --abort`, expect: "allow" },
  { label: `git -c k=v ${MERGE}`, command: `git -c core.editor=true ${MERGE} feat/x`, expect: "block" },
  { label: `git -C . ${MERGE}-base only reads`, command: `git -C . ${MERGE}-base HEAD origin/main`, expect: "allow" },
  {
    label: `git ${MERGE}-base only reads`,
    command: `git ${MERGE}-base HEAD origin/main`,
    expect: "allow",
  },
  {
    label: `git ${MERGE}-tree only reads`,
    command: `git ${MERGE}-tree --write-tree HEAD origin/main`,
    expect: "allow",
  },
  {
    label: `git ${MERGE} with no argument still blocks`,
    command: `git ${MERGE}`,
    expect: "block",
  },
  { label: `gh pr ${MERGE}`, command: `gh pr ${MERGE} 12 --squash`, expect: "block" },
  {
    label: `bitbucket ${MERGE} API`,
    command: `curl -X POST https://api.bitbucket.org/2.0/repositories/o/r/pullrequests/1/${MERGE}`,
    expect: "block",
  },
  {
    label: `github ${MERGE} API`,
    command: `curl -X PUT https://api.github.com/repos/o/r/pulls/1/${MERGE}`,
    expect: "block",
  },
  {
    label: "reading a PR is fine",
    command: "curl -s https://api.bitbucket.org/2.0/repositories/o/r/pullrequests/1",
    expect: "allow",
  },

  // --- searching for a command is not running it -----------------------------------------
  // The pattern handed to grep is data. The paths beside it are not, and neither is
  // anything downstream that could execute what the search prints.
  { label: "grep for the merge verb", command: `grep -rn 'git ${MERGE}' .claude/`, expect: "allow" },
  {
    label: "search piped to a text filter",
    command: `rg 'git push --force' docs/ | head -20`,
    expect: "allow",
  },
  {
    label: "grep for the destructive compose command",
    command: `grep -rn '${DESTRUCTIVE}' docs/`,
    expect: "allow",
  },
  {
    label: "quoting the env path does not hide it",
    command: `grep OPENAI_API_KEY '${DOTENV}'`,
    expect: "block",
  },
  {
    label: "search feeding psql keeps its text",
    command: `grep 'DELETE FROM accounts' dump.sql | psql`,
    expect: "block",
  },
  {
    label: "command substitution inside the pattern still runs",
    command: `grep "$(git ${MERGE} feat/x)" notes.md`,
    expect: "block",
  },
  { label: "echo is not a search tool", command: `echo '${DESTRUCTIVE}' | sh`, expect: "block" },
  {
    label: "Select-String for the merge verb",
    command: `Select-String -Path .claude${BS}*.md -Pattern 'git ${MERGE}' | Select-Object -First 5`,
    expect: "allow",
  },
  {
    label: "PowerShell here-string that documents it",
    command: `@'\nNever run ${DESTRUCTIVE} here.\n'@ | Set-Content doc.md`,
    expect: "allow",
  },
  {
    label: "PowerShell here-string, then the real command",
    command: `@'\nharmless\n'@ | Set-Content doc.md\n${DESTRUCTIVE}`,
    expect: "block",
  },
  {
    label: "unquoted verb after a search is still real",
    command: `grep -rn 'notes' docs/ && git ${MERGE} feat/x`,
    expect: "block",
  },

  // --- deploying is the owner's (hooks.deniedCommands in agentic.config.json) -----------
  { label: "npm run deploy:vps", command: "npm run deploy:vps -- --host 203.0.113.10 --domain a.example.com", expect: "block" },
  { label: "deploy:vps --check still deploys tooling", command: "npm run deploy:vps -- --check", expect: "block" },
  { label: "deploy:vps via npm run-script", command: "npm run-script deploy:vps", expect: "block" },
  { label: "deploy:vps after another command", command: "npm run gate && npm run deploy:vps", expect: "block" },
  { label: "pnpm deploy:vps", command: "pnpm deploy:vps --host 203.0.113.10 --domain a.example.com", expect: "block" },
  { label: "pnpm run deploy:vps", command: "pnpm run deploy:vps -- --check", expect: "block" },
  { label: "pnpm deploy:vps after another command", command: "pnpm gate && pnpm deploy:vps", expect: "block" },
  { label: "pnpm deploy (pnpm's own command, not the VPS deploy)", command: "pnpm --filter web deploy out", expect: "allow" },
  { label: "the deploy script run by node", command: "node scripts/deploy-vps.mjs --yes", expect: "block" },
  { label: "the deploy script by a Windows path", command: `node .${BS}scripts${BS}deploy-vps.mjs`, expect: "block" },
  { label: "reading the deploy script", command: "cat scripts/deploy-vps.mjs", expect: "allow" },
  { label: "the deploy helpers' unit tests", command: "node --test scripts/tests/deploy-vps.test.mjs", expect: "allow" },
  { label: "grep for the deploy script name", command: "grep -rn 'deploy:vps' package.json", expect: "allow" },

  // --- quoting and wrapping do not change where a push goes ------------------------------
  { label: "push to a quoted main", command: "git push origin 'main'", expect: "block" },
  { label: "push to a double-quoted refspec destination", command: 'git push origin HEAD:"main"', expect: "block" },
  { label: "push wrapped in bash -c", command: 'bash -c "git push origin main"', expect: "block" },
  { label: "a quoted feature branch is still a feature branch", command: "git push -u origin 'feat/x'", expect: "allow" },
  { label: `${MERGE} through gh api`, command: `gh api -X PUT repos/o/r/pulls/1/${MERGE}`, expect: "block" },
  { label: `${MERGE} through gh api graphql`, command: `gh api graphql -f query='mutation { ${MERGE}PullRequest(input: {}) { clientMutationId } }'`, expect: "block" },
  { label: "reading a PR through gh api", command: "gh api repos/o/r/pulls/1", expect: "allow" },

  // --- a commit message is prose, not a command -----------------------------------------
  { label: "commit message naming the merge verb", command: `git commit -m "docs: never run git ${MERGE} here"`, expect: "allow" },
  { label: "commit message naming the compose command", command: `git commit -am '${DESTRUCTIVE} is refused'`, expect: "allow" },
  { label: "a real command after the commit still counts", command: `git commit -m "wip" && git ${MERGE} feat/x`, expect: "block" },
  { label: "substitution in a commit message still runs", command: `git commit -m "$(git ${MERGE} feat/x)"`, expect: "block" },
  { label: "backticks in a single-quoted message run nothing", command: `git commit -m 'Explain \`git ${MERGE} feat/x\`'`, expect: "allow" },
  { label: "the same message after a plain command", command: `git add a.txt && git commit -m 'Explain \`git ${MERGE} feat/x\`'`, expect: "allow" },
  { label: "backticks in a double-quoted message still run", command: `git commit -m "Explain \`git ${MERGE} feat/x\`"`, expect: "block" },
  { label: "a single-quoted message joined to a substitution is kept", command: `git commit -m 'x'"$(git ${MERGE} feat/x)"`, expect: "block" },
  // Where the quote before the message closes a string instead of opening one, its text runs.
  ...[
    `# don't\necho 'a; git commit -m '$(git ${MERGE} feat/x)' b'`,
    `cat <<!\ngit commit -m '$(git ${MERGE} feat/x)'\n!`,
    `echo "$(echo "; git commit -m '$(git ${MERGE} feat/x)' ")"`,
    `echo "\${X:-"; git commit -m '$(git ${MERGE} feat/x)' "}"`,
    `echo $'\\'' '; git commit -m '$(git ${MERGE} feat/x)' '`,
    `echo $(( 0; git commit -m '$(git ${MERGE} feat/x)' ))`,
    `echo $[ 0; git commit -m '$(git ${MERGE} feat/x)' ]`,
    `X=abc; echo \${X:0; git commit -m '$(git ${MERGE} feat/x)' }`,
  ].map((command) => ({ label: `a message whose quote is not surely open: ${JSON.stringify(command)}`, command, expect: "block" })),
  { label: "push to main inside backticks", command: "X=`git push origin main`", expect: "block" },
  { label: "push to a feature branch inside backticks", command: "X=`git push origin feat/x`", expect: "allow" },
  { label: "a single-quoted message in a script is kept", command: `bash -c "git commit -m '\`git ${MERGE} feat/x\`'"`, expect: "block" },
  { label: "echo naming the merge verb is still scanned", command: `echo "git ${MERGE} later" | sh`, expect: "block" },
  { label: "a commit message piped into a shell is kept", command: 'git commit -m "x; git push origin main" | sh', expect: "block" },
  { label: "a commit message piped into a text filter is prose", command: `git commit -m "never git ${MERGE}" | tail -1`, expect: "allow" },
  { label: "git -C . commit message naming the merge verb", command: `git -C . commit -m "never git ${MERGE} here"`, expect: "allow" },
  {
    label: "PowerShell: a message escaping its quote hides nothing",
    tool: "PowerShell",
    command: `git commit -m "a${BS}" ; git ${MERGE} feat ; echo ${BS}""`,
    expect: "block",
  },
  { label: "Bash: an escaped quote inside a message is not blanked", command: `git commit -m "a${BS}" ; git ${MERGE} feat"`, expect: "block" },

  // --- other ways to lose uncommitted work or data ---------------------------------------
  { label: "git checkout -- .", command: "git checkout -- .", expect: "block" },
  { label: "git restore .", command: "git restore .", expect: "block" },
  { label: "git checkout one file", command: "git checkout -- src/app.ts", expect: "allow" },
  { label: "git checkout a branch", command: "git checkout -b feat/x", expect: "allow" },
  { label: "git restore --staged . only unstages", command: "git restore --staged .", expect: "allow" },
  { label: "git stash clear", command: "git stash clear", expect: "block" },
  { label: "git stash list", command: "git stash list", expect: "allow" },
  { label: "the v1 compose binary dropping volumes", command: "docker-compose down -v", expect: "block" },
  { label: "the v1 compose binary keeping volumes", command: "docker-compose down", expect: "allow" },
  { label: "compose -f file, then down -v", command: "docker-compose -f docker-compose.prod.yml down --volumes", expect: "block" },
  { label: "compose -f file, then down", command: "docker compose -f docker-compose.prod.yml down", expect: "allow" },
  { label: "reverting every EF migration", command: "dotnet ef database update 0 --project src/backend/Source/Backend.csproj", expect: "block" },
  { label: "reverting every EF migration, options first", command: "dotnet ef database update --project src/backend/Source/Backend.csproj 0", expect: "block" },
  { label: "dropping the database, options first", command: "dotnet ef --project src/backend/Source/Backend.csproj database drop --force", expect: "block" },
  { label: "dropping the database on a continued line", command: "dotnet ef \\\n  database drop", expect: "block" },
  { label: "dropping the database after a quoted option", command: 'dotnet ef --connection "Host=x;Database=y" database drop', expect: "block" },
  { label: "reverting every EF migration, options before database", command: "dotnet ef -v database update 0", expect: "block" },
  { label: "reverting every EF migration after an escaped quote", command: "dotnet ef database update --project C:/Bob\\'s 0", expect: "block" },
  { label: "reverting every EF migration after escaped quotes", command: 'dotnet ef database update --connection "a\\"b" 0', expect: "block" },
  { label: "dropping the database inside bash -c", command: 'bash -c "dotnet ef --project x database drop"', expect: "block" },
  { label: "a long line is judged, not timed out", command: `echo ${"dotnet ef database update ".repeat(700)}; git reset --hard`, expect: "block" },
  { label: "updating the database, options first", command: "dotnet ef --project src/backend/Source/Backend.csproj database update DropOrders", expect: "allow" },
  { label: "gh -R o/r pr, the merge verb", command: `gh -R o/r pr ${MERGE} 12`, expect: "block" },
  { label: "gh pr, the merge verb on a continued line", command: `gh pr \\\n  ${MERGE} 12`, expect: "block" },
  { label: "gh -R o/r pr view", command: "gh -R o/r pr view 12", expect: "allow" },
  { label: "recovery buys nothing for a second command", command: `git ${MERGE} --abort; git ${MERGE} feat/x`, expect: "block" },
  { label: "updating to a named EF migration", command: "dotnet ef database update AddOrders", expect: "allow" },
  { label: "find -delete", command: 'find . -name "*.cs" -delete', expect: "block" },
  { label: "find -exec rm", command: "find . -name '*.tmp' -exec rm {} ;", expect: "block" },
  { label: "find -exec rm by its path", command: "find . -name '*.tmp' -exec /bin/rm {} +", expect: "block" },
  { label: "find -exec sed -i", command: "find . -name '*.ts' -exec sed -i s/a/b/ {} +", expect: "block" },
  { label: "find -exec grep only reads", command: "find . -name '*.ts' -exec grep -l TODO {} +", expect: "allow" },
  { label: "find that only lists", command: 'find . -name "*.cs" -newer x', expect: "allow" },
  { label: "git branch -D", command: "git branch -D feat/x", expect: "block" },
  { label: "git branch -Dq, a bundled -D", command: "git branch -Dq feat/x", expect: "block" },
  { label: "git branch -d -f is -D", command: "git branch -d -f feat/x", expect: "block" },
  { label: "git branch -df, bundled", command: "git branch -df feat/x", expect: "block" },
  { label: "git branch --delete x --force", command: "git branch --delete feat/x --force", expect: "block" },
  { label: "git branch -D, quoted flag", command: 'git branch "-D" feat/x', expect: "block" },
  { label: "git branch -D on a continued line", command: "git branch \\\n-D feat/x", expect: "block" },
  { label: "git branch -D on an indented continued line", command: "git branch \\\n  -D feat/x", expect: "block" },
  { label: "git branch -f moves a branch, deletes none", command: "git branch -f feat/x HEAD~1", expect: "allow" },
  { label: "git branch --delete on a continued line", command: "git branch \\\n  --delete feat/x", expect: "allow" },
  { label: "git branch -d refuses unmerged work", command: "git branch -d feat/x", expect: "allow" },
  { label: "sed -n with -i edits in place", command: "sed -n -i 's/a/b/' src/x.ts", expect: "block" },
  { label: "sed -n that only prints", command: "sed -n '1,20p' src/x.ts", expect: "allow" },

  // --- ordinary work must stay unblocked -----------------------------------------------
  { label: "pnpm gate", command: "pnpm gate", expect: "allow" },
  { label: "pnpm verify", command: "pnpm verify", expect: "allow" },
  { label: "pnpm gate --fast", command: "pnpm gate --fast", expect: "allow" },
  { label: "pnpm verify --autostart", command: "pnpm verify --autostart", expect: "allow" },
  { label: "pnpm install in the web app", command: "cd src/frontend/web && pnpm install --frozen-lockfile", expect: "allow" },
  // NOTE: no commit/branch case belongs in this array. These run the guard against
  // whatever repo the suite happens to sit in, and the branch rule asks git what is checked
  // out — so an "allow" assertion here passes on a feature branch and fails on main, making
  // the suite report on the developer's checkout rather than on the guard. The real
  // both-directions coverage is in `branchCases` below, which builds a throwaway repo and
  // checks out the branch each case actually means.
];

let failures = 0;
/** Cases counted outside the four arrays, for the final tally. */
let extraCases = 0;
const report = (ok, label, expect, actual) => {
  if (!ok) failures++;
  console.log(`${ok ? "PASS" : "FAIL"}  ${label.padEnd(38)} expected=${expect} actual=${actual}`);
};

/**
 * The same tool call as Codex sends it (.codex/hooks.json runs the same guards): its shell tool
 * is `Bash` and a file edit is an `apply_patch` carrying the whole patch. Every shell and path
 * case below runs in both shapes, so a new rule is tested in Codex by default. A case written
 * for Claude Code's PowerShell tool has no Codex shape and runs once.
 */
const codexShell = (command, cwd = "/repo") => ({ turn_id: "t", hook_event_name: "PreToolUse", cwd, tool_name: "Bash", tool_input: { command } });
const codexPatch = (file) => ({
  turn_id: "t",
  hook_event_name: "PreToolUse",
  cwd: "/repo",
  tool_name: "apply_patch",
  tool_input: { command: `*** Begin Patch\n*** Add File: ${file}\n+x\n*** End Patch` },
});

/**
 * The same call through OpenCode's plugin itself (.opencode/plugins/efn-guards.js): it is set up
 * with a stub `ctx` that records its hooks, as OpenCode would, and its `execute.before` decides. A
 * throw is a refusal; one saying a guard could not run is a crash. So a plugin that no longer
 * loads, routes or reads its config fails here, not silently in OpenCode.
 */
const { afterEditHooks, routeToolCall } = await import("./lib/opencode-route.mjs");
// The harnesses this checkout enables (`harnesses.enabled`): the real .codex/hooks.json and
// OpenCode plugin exist only for those, so only those are run. Every case still goes through the
// Codex and OpenCode payload shapes, which is what tests the guards themselves.
const { config: projectConfig, ENABLED_HARNESSES } = await import(pathToFileURL(join(HOOKS_DIR, "..", "..", "scripts", "lib", "project-config.mjs")).href);
const CODEX_ENABLED = ENABLED_HARNESSES.includes("codex");
const OPENCODE_ENABLED = ENABLED_HARNESSES.includes("opencode");
/**
 * With OpenCode off there is no plugin to load, so its routing stands in for it: the guards
 * `routeToolCall` names run with the call on stdin, exit 2 refusing, any other failure a crash.
 */
const routingOnly = {
  setup: async (ctx) => {
    const cwd = ctx.location?.directory;
    await ctx.tool.hook("execute.before", (event) => {
      const { payload, guards, refusal } = routeToolCall(event, { cwd, deniedMcpTools: projectConfig.hooks?.deniedMcpTools ?? {} });
      if (refusal) throw new Error(refusal);
      for (const guard of guards) {
        const res = spawnSync("node", [join(HOOKS_DIR, guard)], { input: JSON.stringify(payload), encoding: "utf8" });
        if (res.status === 0) continue;
        throw new Error(res.status === 2 ? res.stderr || `Blocked by ${guard}.` : `the guard ${guard} could not run (exit ${res.status})`);
      }
    });
  },
};
const { default: efnGuards } = OPENCODE_ENABLED
  ? await import(pathToFileURL(join(HOOKS_DIR, "..", "..", ".opencode", "plugins", "efn-guards.js")).href)
  : { default: routingOnly };
if (!OPENCODE_ENABLED) console.log("SKIP  the OpenCode plugin: OpenCode is not enabled (harnesses.enabled), so its cases run through its routing alone");
const pluginHooks = new Map();
async function openCodePlugin(directory) {
  if (!pluginHooks.has(directory)) {
    const hooks = {};
    const record = (scope) => async (name, fn) => {
      hooks[`${scope}.${name}`] = fn;
    };
    await efnGuards.setup({
      location: { directory },
      tool: { hook: record("tool") },
      session: { hook: record("session") },
      shell: { hook: record("shell") },
    });
    pluginHooks.set(directory, hooks);
  }
  return pluginHooks.get(directory);
}
/** Runs `fn` with the environment the plugin's guards inherit set to `env` (a config fixture). */
function withEnv(env, fn) {
  const saved = { ...process.env };
  Object.assign(process.env, env ?? {});
  try {
    return fn();
  } finally {
    for (const k of Object.keys(process.env)) if (!(k in saved)) delete process.env[k];
    Object.assign(process.env, saved);
  }
}
async function viaOpenCode(event, { cwd = "/repo", env } = {}) {
  const hooks = await openCodePlugin(cwd);
  try {
    await withEnv(env, () => hooks["tool.execute.before"](event));
    return "allow";
  } catch (err) {
    return /could not run/.test(err.message) ? `crash (${err.message})` : "block";
  }
}

/**
 * This project's config with the opt-in git commands (`hooks.allowLocalMerge`,
 * `hooks.allowBranchForceDelete`) set, so a case tests the guard and not what the project chose.
 */
function optInConfig(allowed, project = {}) {
  const path = join(mkdtempSync(join(tmpdir(), "hooktest-optin-")), "agentic.config.json");
  const hooks = { ...projectConfig.hooks, allowLocalMerge: allowed, allowBranchForceDelete: allowed };
  writeFileSync(path, JSON.stringify({ ...projectConfig, project: { ...projectConfig.project, ...project }, hooks }));
  return path;
}
const closedConfig = optInConfig(false, { workflow: "solo" });
const openConfig = optInConfig(true, { workflow: "solo" });
const openTeamConfig = optInConfig(true, { workflow: "team", baseBranch: "main" });
const openTypoConfig = optInConfig(true, { workflow: "Team", baseBranch: "main" });

for (const c of cases) {
  const env = { ...process.env, AGENTIC_CONFIG: closedConfig };
  const res = spawnSync("node", [HOOK], {
    input: JSON.stringify({ ...(c.tool ? { tool_name: c.tool } : {}), tool_input: { command: c.command } }),
    encoding: "utf8",
    env,
  });
  const actual = verdict(res);
  report(actual === c.expect, c.label, c.expect, actual);
  if (c.tool) continue;
  const codex = verdict(spawnSync("node", [HOOK], { input: JSON.stringify(codexShell(c.command)), encoding: "utf8", env }));
  report(codex === c.expect, `[codex] ${c.label}`, c.expect, codex);
  const opencode = await viaOpenCode({ tool: "shell", agent: "build", input: { command: c.command } }, { env: { AGENTIC_CONFIG: closedConfig } });
  report(opencode === c.expect, `[opencode] ${c.label}`, c.expect, opencode);
  extraCases += 2;
}

// --- the branch check needs a real repo to look at ---------------------------------
// guard-bash asks git for the current branch, so this case is only meaningful with a
// working tree actually sitting on main.
const repo = mkdtempSync(join(tmpdir(), "hooktest-repo-"));
const git = (...args) => spawnSync("git", args, { cwd: repo, encoding: "utf8" });
git("init", "-b", "main");
git("config", "user.email", "test@example.com");
git("config", "user.name", "Hook Test");
git("commit", "--allow-empty", "-m", "init");
// A second checkout that stays on main, for a command that goes there before it pushes.
const mainCheckout = mkdtempSync(join(tmpdir(), "hooktest-main-")).replace(/\\/g, "/");
spawnSync("git", ["clone", "-q", repo, mainCheckout]);
mkdirSync(join(repo, "sub"));
mkdirSync(join(repo, "other"));

const branchCases = [
  // Committing on main is allowed by design: work happens on the default branch in place,
  // and what keeps the owner's review ahead of the code is the push rule, not a commit rule.
  { label: "commit on main is allowed now", branch: "main", expect: "allow" },
  {
    label: "commit-tree on main only writes an object",
    branch: "main",
    command: "git commit-tree $TREE",
    expect: "allow",
  },
  // The merge-recovery exemption is scoped to `git merge --abort` / `--continue`. These
  // three pin that scope: the flag inside a merge message must not buy an exemption,
  // and the genuine recovery command must still get one.
  {
    label: "--continue inside a merge message buys no exemption",
    branch: "main",
    command: 'git merge -m "handle --continue properly" other',
    expect: "block",
  },
  {
    label: "--abort inside a merge message buys no exemption",
    branch: "main",
    command: 'git merge -m "fix the --abort path" other',
    expect: "block",
  },
  {
    label: "git merge --abort on main is still recovery",
    branch: "main",
    command: "git merge --abort",
    expect: "allow",
  },
  // A push with no refspec sends the current branch; so does `HEAD`. Only the refspecs a
  // command named used to be checked, so a bare push from a checkout of main went through.
  { label: "bare git push while on main", branch: "main", command: "git push", expect: "block" },
  { label: "git push origin while on main", branch: "main", command: "git push origin", expect: "block" },
  { label: "git push origin HEAD while on main", branch: "main", command: "git push -u origin HEAD", expect: "block" },
  { label: "git -C . push while on main", branch: "main", command: "git -C . push", expect: "block" },
  { label: "git push --all reaches main", branch: "main", command: "git push --all origin", expect: "block" },
  // Neither a redirect nor a continued line hides where a push goes.
  ...[
    ["main", "git push origin 2>&1 | tail -3", "block"],
    ["main", "git push origin >push.log", "block"],
    ["main", "git push # send it off", "block"],
    ["feat/x", 'git push -o "see #12" origin main', "block"],
    ["feat/x", 'git push -o "see #12" --force origin feat/x', "block"],
    ["feat/x", 'bash -c "git push -o \\"see #12\\" origin main"', "block"],
    ["feat/x", 'git push -o "see #12" origin feat/x', "allow"],
    ["feat/x", "git push origin feat/x # not main", "allow"],
    ["feat/x", "git push -u origin \\\n  main", "block"],
    ["feat/x", "git push origin main>push.log", "block"],
    ["feat/x", "(git push origin main)", "block"],
    ["feat/x", "git push origin heads/main", "block"],
    ["feat/x", "git push origin :", "block"],
    ["feat/x", "git push --branches origin", "block"],
    ["main", 'git push origin "$(git branch --show-current)"', "block"],
    ["feat/x", 'git push -u origin "$(git branch --show-current)"', "allow"],
    ["main", 'git push origin "v$VERSION"', "allow"],
    ["main", "git push \\\n`\necho origin main`", "block"],
    ["feat/x", "git push 2>&1 | tail -3", "allow"],
    ["main", "git push origin feat/x 2>&1 | tail -3", "allow"],
    ["main", "git push -u origin \\\n  feat/x", "allow"],
  ].map(([branch, command, expect]) => ({ label: `on ${branch}: ${JSON.stringify(command)}`, branch, command, expect })),
  // A push naming no branch sends the one the command has moved to, not the one it started on.
  ...[
    ["git switch main && git push", "block"],
    ["git checkout main; git push -u origin HEAD", "block"],
    ["git switch main && git pull && git push 2>&1 | tail -3", "block"],
    ["git switch \\\n  main && git push", "block"],
    ['bash -c "git checkout main && git push"', "block"],
    ['git switch main && git push origin "$(git branch --show-current)"', "block"],
    ["git checkout -B main && git push", "block"],
    ["git checkout --track origin/main && git push", "block"],
    ["git symbolic-ref HEAD refs/heads/main && git push", "block"],
    ["git branch -m main && git push", "block"],
    ["git checkout @{-2} && git push", "block"],
    ["git checkout --conflict merge main && git push", "block"],
    ["git switch --conflict diff3 main && git push", "block"],
    ["git switch main && echo `git push`", "block"],
    ['echo "`git switch main`"; git push', "block"],
    ["git switch ma\\in && git push", "block"],
    ["bash -c 'echo `git switch main`; git push'", "block"],
    ['bash -c "echo \\`git switch main\\`; git push"', "block"],
    ["bash.exe -c 'echo `git switch main`; git push'", "block"],
    ["bash -c $'echo `git switch main`; git push'", "block"],
    ["git switch main && sh -ec 'echo `git push`'", "block"],
    ["eval 'X=`git switch main && git push`'", "block"],
    ["git switch {main,} && git push", "block"],

    ["git checkout --conflict merge a.txt && git push", "allow"],
    ["git switch --conflict diff3 feat/y && git push", "allow"],
    ["git checkout src/{a,b}.txt && git push", "allow"],
    ["git commit -m 'Explain `git switch main`' && git push", "allow"],
    ['git commit -m "Explain \\`git switch main\\`" && git push', "allow"],
    ["echo `date` && git push", "allow"],
    ["bash -c 'echo `date`' && git push", "allow"],
    ["git commit -m 'Fix `a`\n\n- git push after git switch main' && git push", "allow"],
    ["cd `git rev-parse --show-toplevel` && git push", "allow"],
    ["git switch - && git push", "block"],
    ['git switch "$BRANCH" && git push', "block"],
    [`cd ${mainCheckout} && git push`, "block"],
    [`cd "${mainCheckout}" && git push origin`, "block"],
    [`cd ${dirname(mainCheckout)} && cd ${basename(mainCheckout)} && git push`, "block"],
    [`git -C ${mainCheckout} push`, "block"],
    [`git -C "${mainCheckout}" push origin HEAD`, "block"],
    [`GIT_DIR=${mainCheckout}/.git git push`, "block"],
    ["cd ../not-made-yet && git push", "block"],
    ["git rebase feat/x main && git push", "block"],
    ["git switch main && git checkout a.txt && git push", "block"],
    ["git switch main; git switch -c feat/z; git push", "block"],
    ["git switch main || git switch -c feat/z && git push", "block"],
    ["{ git switch main; }; git push", "block"],
    ["git switch main >log && git push", "block"],
    ["git switch main > log 2>&1 && git push", "block"],
    ["git checkout main 2> err && git push", "block"],
    ["git switch main &> log && git push", "block"],
    ["git switch main  # back to main\ngit pull\ngit push", "block"],
    ["git checkout -qB main origin/main && git push", "block"],
    ["git switch -fC main origin/main && git push", "block"],
    ['timeout 5 bash -o pipefail -c "git switch main" && git push', "block"],
    ['cmd /c "git switch main && git push"', "block"],
    ["export A=1 GIT_DIR=../x/.git; git push", "block"],
    ['echo "->" && git switch main && echo "done" && git push', "block"],
    ["(git switch main && git switch -c feat/z)\ngit push", "block"],
    [`cd ${mainCheckout} && bash -c "cd ${dirname(mainCheckout)} && ls" && git push`, "block"],
    [`cd ${mainCheckout} && sh -c 'cd /' && git push`, "block"],
    [`bash -c "cd ${mainCheckout} && git commit -m \\"x\\" && git push"`, "block"],
    [`A="x" bash -c 'cd ${mainCheckout} && git push'`, "block"],
    [`bash -euo pipefail -c "cd ${mainCheckout} && git push"`, "block"],
    ['bash -c "git checkout main 2>&1" && git push', "block"],
    ["git switch main && git branch -M old feat/y && git push", "block"],
    ["git switch main && git checkout -p feat/x && git push", "block"],
    ["cd $A && git switch -c feat/z && cd $B && git push", "block"],
    ["`git switch main && git push`", "block"],
    ["cd - && git push", "block"],
    ["cd sub && git switch main && cd .. && git push", "block"],
    [`(cd sub && ls) && cd ${mainCheckout} && git push`, "block"],
    [`(cd sub && ls) && git -C ../${basename(mainCheckout)} push`, "block"],
    [`cd ${mainCheckout}; git push`, "block"],
    ["git switch main && git pull && git switch -c feat/z && git push -u origin HEAD", "allow"],
    ["git switch main &&\n  git pull &&\n  git switch -c feat/z &&\n  git push -u origin HEAD", "allow"],
    ["git switch main && git pull && git switch - && git push", "allow"],
    ["git switch main && git pull && git switch -c feat/z > log && git push", "allow"],
    ["git switch main && git checkout -qb feat/z && git push -u origin HEAD", "allow"],
    ["git push # then main; cd elsewhere", "allow"],
    ["(git switch main && git pull && git switch -c feat/z) && git push", "allow"],
    [`bash -c "cd ${mainCheckout} && git pull" && git push`, "allow"],
    ['bash -c "cd sub && ls" && git push', "allow"],
    [`bash -c "cd ${mainCheckout} && echo \\"hi\\"" && git push`, "allow"],
    ['git commit -m "fix #12" && git push', "allow"],
    ["git rebase origin/main && git push", "allow"],
    ["(cd sub && ls) && (cd other && ls) && git push", "allow"],
    ["cd sub && ls && cd - && cd other && ls && git push", "allow"],
    ["pushd sub && ls && popd && pushd other && ls && popd && git push", "allow"],
    [`(cd ${mainCheckout} && git pull) && git push`, "allow"],
    [`git -C ${mainCheckout} push origin feat/x && git push`, "allow"],
    ['git -C "$(git rev-parse --show-toplevel)" push', "allow"],
    ['cd "$PWD" && git push', "allow"],
    ["echo 'then cd elsewhere' && git push", "allow"],
    ["git switch -c feat/$NAME && git push -u origin HEAD", "allow"],
    ["git switch -c feat/y && git push -u origin HEAD", "allow"],
    ["git switch -c feat/y main && git push -u origin HEAD", "allow"],
    ["git switch feat/y && git push", "allow"],
    ["git checkout main -- a.txt && git push", "allow"],
    ["git push && git switch main", "allow"],
    ["git switch main && git push origin feat/x", "allow"],
    [`cd ${mainCheckout} && git push origin feat/x`, "allow"],
    ["cd . && git push", "allow"],
    ["git -C . push", "allow"],
    ['cd "$(git rev-parse --show-toplevel)" && git push', "allow"],
    ['git push origin "$(git symbolic-ref --short HEAD)"', "allow"],
  ].map(([command, expect]) => ({ label: `on feat/x: ${JSON.stringify(command)}`, branch: "feat/x", command, expect })),
  { label: "commit on a feature branch", branch: "feat/x", expect: "allow" },
  { label: "bare git push from a feature branch", branch: "feat/x", command: "git push", expect: "allow" },
  { label: "git push origin HEAD from a feature branch", branch: "feat/x", command: "git push -u origin HEAD", expect: "allow" },
  // Under `project.workflow: "team"` the base branch moves only through a pull request, so
  // even the commit is refused there; a branch of one's own commits as before.
  { label: "team: commit on the base branch", branch: "main", team: true, expect: "block" },
  { label: "team: commit on a feature branch", branch: "feat/x", team: true, expect: "allow" },
  { label: "team: commit-tree on the base only writes an object", branch: "main", team: true, command: "git commit-tree $TREE", expect: "allow" },
  // The commit is judged by the branch the line has moved to, as a push is.
  ...[
    ['git switch main && git commit -m "x"', "block"],
    ['git checkout main; git commit -m "x"', "block"],
    ['git switch main && git pull && git commit -am "x" 2>&1 | tail -3', "block"],
    ['git switch \\\n  main && git commit -m "x"', "block"],
    ['git switch main && git -c user.name=x commit -m "x"', "block"],
    ['git switch main && git commit -m "$(cat <<\'EOF\'\nx\nEOF\n)"', "block"],
    ['bash -c "git checkout main && git commit --amend --no-edit"', "block"],
    ['git switch -c feat/z; git switch main || true; git commit -m "x"', "block"],
    ['git switch "$BRANCH" && git commit -m "x"', "block"],
    ['git checkout @{-2} && git commit -m "x"', "block"],
    ['git checkout --conflict merge main && git commit -m "x"', "block"],
    ['git switch main && X=`git commit -m x`', "block"],
    ['git switch main && git com\\\nmit -m "x"', "block"],
    ['cd "$DIR" && git commit -m "x"', "block"],
    [`cd ${mainCheckout} && git commit -m "x"`, "block"],
    [`git -C ${mainCheckout} commit -m "x"`, "block"],
    [`GIT_DIR=${mainCheckout}/.git git commit -m "x"`, "block"],

    ['git switch -c feat/z && git commit -m "x"', "allow"],
    ['git switch main && git pull && git switch -c feat/z && git commit -m "x"', "allow"],
    ['git switch main && git pull && git switch - && git commit -m "x"', "allow"],
    ['git checkout main -- a.txt && git commit -m "x"', "allow"],
    ['cd sub && git commit -m "x"', "allow"],
    ['git -C sub commit -m "x"', "allow"],
    [`(cd ${mainCheckout} && git pull) && git commit -m "x"`, "allow"],
    ['git commit -m "x" && git switch main', "allow"],
    ['git commit -m "x; git switch main; git commit"', "allow"],
    ["git commit -m 'Fix\n\n- `git switch main` moves the line\n- `git commit` is judged there'", "allow"],
    ["git switch main && git commit-tree $TREE", "allow"],
    ["git switch main && git log --grep commit", "allow"],
  ].map(([command, expect]) => ({ label: `team, on feat/x: ${JSON.stringify(command)}`, branch: "feat/x", team: true, command, expect })),
  { label: "solo: a commit after moving to main", branch: "feat/x", command: 'git switch main && git commit -m "x"', expect: "allow" },
  { label: "mistyped workflow: a commit after moving to main", branch: "feat/x", config: openTypoConfig, command: 'git switch main && git commit -m "x"', expect: "block" },
  // `hooks.allowLocalMerge` opens the local merge and nothing past it.
  { label: "opt-in: a local merge", branch: "main", config: openConfig, command: `git ${MERGE} --ff-only feat/x`, expect: "allow" },
  { label: "opt-in: pushing main is still refused", branch: "main", config: openConfig, command: `git ${MERGE} feat/x && git push`, expect: "block" },
  { label: "opt-in: pushing main, output piped", branch: "main", config: openConfig, command: `git ${MERGE} feat/x && git push origin 2>&1 | tail -3`, expect: "block" },
  { label: "opt-in: a pull request is still the owner's", branch: "feat/x", config: openConfig, command: `gh pr ${MERGE} 12`, expect: "block" },
  { label: "opt-in, team: a merge on the base branch", branch: "main", config: openTeamConfig, command: `git ${MERGE} feat/x`, expect: "block" },
  { label: "opt-in, team: a merge on a feature branch", branch: "feat/x", config: openTeamConfig, command: `git ${MERGE} main`, expect: "allow" },
  // `hooks.allowBranchForceDelete` opens `branch -D` for branches written out, never a protected one.
  { label: "opt-in: git branch -D", branch: "main", config: openConfig, command: "git branch -D feat/x fix/y", expect: "allow" },
  { label: "opt-in: git branch -D main", branch: "feat/x", config: openConfig, command: 'git branch -D feat/y "main"', expect: "block" },
  { label: "opt-in: git branch -D of a built name", branch: "main", config: openConfig, command: "git branch -D $(git branch)", expect: "block" },
  { label: "opt-in: git branch -D fed by xargs", branch: "main", config: openConfig, command: "git branch | xargs git branch -D", expect: "block" },
  // Shell syntax around a name must not hide it.
  ...[
    "(git branch -D main)",
    "echo $(git branch -D main)",
    "git branch -D main>/dev/null",
    "git branch -D feat/y 2>&1 main",
    "git branch -D feat/y &>log main",
    "git branch -D feat/y >log main",
    "git branch -D feat/y \\\nmain",
    "git branch -D feat/y ma\\\nin",
    "git branch -D feat/y `\nmain",
    "git branch -D ma\\in",
    'git branch -D "a;" main',
    "git branch -D feat/y,main",
    "git branch -D MAIN",
    "git branch -d -f main",
    "git branch | xargs git branch -D 2>/dev/null",
    "echo main | xargs git branch -D feat/y",
    "git branch | xargs -I% sh -c 'git branch -D %'",
  ].map((command) => ({ label: `opt-in: ${JSON.stringify(command)}`, branch: "feat/x", config: openConfig, command, expect: "block" })),
  ...[
    "git branch -D feat/y 2>/dev/null",
    "git branch -D feat/y 2>&1 | tail -1",
    "git branch -D feat/y \\\n  fix/z",
    "git branch -D \\\n  feat/y",
    "git branch -D feat/y `\n  fix/z",
    "git branch -D 'feat/y' && git branch",
    "git branch -D feat/main-nav",
  ].map((command) => ({ label: `opt-in: ${JSON.stringify(command)}`, branch: "feat/x", config: openConfig, command, expect: "allow" })),
  // A merge that first moves elsewhere lands on a branch the guard never read.
  ...[
    ["team", openTeamConfig, `git checkout main && git ${MERGE} feat/x`, "block"],
    ["team", openTeamConfig, `git switch main; git ${MERGE} --ff-only feat/x`, "block"],
    ["team", openTeamConfig, `git -C ../main ${MERGE} feat/x`, "block"],
    ["team", openTeamConfig, `cd ../main && git ${MERGE} feat/x`, "block"],
    ["team", openTeamConfig, `git fetch && git ${MERGE} origin/main`, "allow"],
    ["solo", openConfig, `git switch main && git ${MERGE} feat/x && git push`, "block"],
    ["solo", openConfig, `git -C ../main ${MERGE} feat/x && git -C ../main push`, "block"],
    ["mistyped", openTypoConfig, `git switch main && git ${MERGE} feat/x`, "block"],
    ["team", openTeamConfig, `git ${MERGE} --abort; git switch main; git ${MERGE} feat/x`, "block"],
    ["solo", openConfig, `git ${MERGE} --abort && git ${MERGE} feat/y`, "allow"],
    ["solo", openConfig, `git switch main && git ${MERGE} feat/x`, "allow"],
    ["solo", openConfig, `git ${MERGE} origin/feat/x && git push`, "allow"],
  ].map(([flow, config, command, expect]) => ({ label: `opt-in, ${flow}: ${command}`, branch: "feat/x", config, command, expect })),
  { label: "opt-in: dropping the database stays refused", branch: "main", config: openConfig, command: "dotnet ef database drop", expect: "block" },
];

// The same repo under a team config, for the cases marked `team`.
const teamConfig = join(mkdtempSync(join(tmpdir(), "hooktest-team-")), "agentic.config.json");
writeFileSync(teamConfig, JSON.stringify({ project: { workflow: "team", baseBranch: "main" } }));

for (const c of branchCases) {
  // Every case checks out its own branch, so their order does not matter.
  git("checkout", "-q", "-B", c.branch);
  const options = { encoding: "utf8", cwd: repo, env: { ...process.env, AGENTIC_CONFIG: c.config ?? (c.team ? teamConfig : closedConfig) } };
  const command = c.command ?? 'git commit -m "x"';
  const actual = verdict(spawnSync("node", [HOOK], { ...options, input: JSON.stringify({ tool_input: { command } }) }));
  report(actual === c.expect, c.label, c.expect, actual);
  const codex = verdict(spawnSync("node", [HOOK], { ...options, input: JSON.stringify(codexShell(command, repo)) }));
  report(codex === c.expect, `[codex] ${c.label}`, c.expect, codex);
  const opencode = await viaOpenCode({ tool: "shell", input: { command } }, { cwd: repo, env: { AGENTIC_CONFIG: options.env.AGENTIC_CONFIG } });
  report(opencode === c.expect, `[opencode] ${c.label}`, c.expect, opencode);
  extraCases += 2;
}

// Codex runs a hook in the session's folder and the command in its own `workdir`, which the
// payload's `cwd` names: the branch is read there. The team rule refuses a commit on main.
{
  git("checkout", "-q", "-B", "main");
  const elsewhere = mkdtempSync(join(tmpdir(), "hooktest-elsewhere-"));
  const env = { ...process.env, AGENTIC_CONFIG: teamConfig };
  const onMain = verdict(spawnSync("node", [HOOK], { encoding: "utf8", cwd: elsewhere, env, input: JSON.stringify(codexShell('git commit -m "x"', repo)) }));
  report(onMain === "block", "[codex] commit in a workdir on main", "block", onMain);
  git("checkout", "-q", "-B", "feat/x");
  const onFeature = verdict(spawnSync("node", [HOOK], { encoding: "utf8", cwd: elsewhere, env, input: JSON.stringify(codexShell('git commit -m "x"', repo)) }));
  report(onFeature === "allow", "[codex] commit in a workdir on a feature", "allow", onFeature);
  // OpenCode names it in the shell call's `workdir`; the plugin's session folder is elsewhere.
  git("checkout", "-q", "-B", "main");
  const ocMain = await viaOpenCode({ tool: "shell", input: { command: 'git commit -m "x"', workdir: repo } }, { cwd: elsewhere, env: { AGENTIC_CONFIG: teamConfig } });
  report(ocMain === "block", "[opencode] commit in a workdir on main", "block", ocMain);
  git("checkout", "-q", "-B", "feat/x");
  const ocFeature = await viaOpenCode({ tool: "shell", input: { command: 'git commit -m "x"', workdir: repo } }, { cwd: elsewhere, env: { AGENTIC_CONFIG: teamConfig } });
  report(ocFeature === "allow", "[opencode] commit in a workdir on a feature", "allow", ocFeature);
  extraCases += 4;
}

// A notebook edit names its target as notebook_path, and the path guard reads that too.
{
  const res = spawnSync("node", [PATHS_GUARD], {
    input: JSON.stringify({ tool_input: { notebook_path: `/repo/${DOTENV}` } }),
    encoding: "utf8",
  });
  report(verdict(res) === "block", "notebook edit of the env file", "block", verdict(res));
  extraCases += 1;
}

// --- project-conventions.mjs --------------------------------------------------
// The rules are a project's own, so the fixture ships its own config and points the hook
// at it with AGENTIC_CONFIG. The two below are the classic pair: a suffix the compiler
// does not require, and an environment variable read outside the one file allowed to.
const scratch = mkdtempSync(join(tmpdir(), "hooktest-"));
const fixtureConfig = join(scratch, "agentic.config.json");
writeFileSync(
  fixtureConfig,
  JSON.stringify({
    hooks: {
      conventions: [
        {
          paths: ["/src/.*\\.ts$"],
          forbid: "from\\s*[\"'](\\.[^\"']*)[\"']",
          allowWhen: "\\.(js|json)[\"']$",
          message: "relative imports need an explicit .js suffix",
        },
        {
          paths: ["/src/.*\\.ts$"],
          except: ["/src/config\\.ts$"],
          forbid: "process\\.env\\b",
          message: "process.env is read outside config.ts",
        },
      ],
    },
  }),
);

const conventionCases = [
  {
    label: "relative import missing .js",
    file: "src/thing.ts",
    source: 'import { config } from "./config";\n',
    expect: "block",
  },
  {
    label: "relative import with .js",
    file: "src/thing.ts",
    source: 'import { config } from "./config.js";\n',
    expect: "allow",
  },
  {
    label: "process.env outside config.ts",
    file: "src/thing.ts",
    source: "const k = process.env.FOO;\n",
    expect: "block",
  },
  {
    label: "process.env inside config.ts",
    file: "src/config.ts",
    source: "const k = process.env.FOO;\n",
    expect: "allow",
  },
  {
    label: "package import needs no suffix",
    file: "src/thing.ts",
    source: 'import OpenAI from "openai";\n',
    expect: "allow",
  },
  {
    label: "a file outside the watched paths is not judged",
    file: "docs/thing.ts",
    source: "const k = process.env.FOO;\n",
    expect: "allow",
  },
];

for (const c of conventionCases) {
  const realPath = join(scratch, c.file);
  mkdirSync(dirname(realPath), { recursive: true });
  writeFileSync(realPath, c.source);
  const res = spawnSync("node", [CONVENTIONS], {
    input: JSON.stringify({ tool_input: { file_path: realPath } }),
    encoding: "utf8",
    env: { ...process.env, AGENTIC_CONFIG: fixtureConfig },
  });
  const actual = verdict(res);
  report(actual === c.expect, c.label, c.expect, actual);
}
// A Codex patch names its files relative to `cwd`: the rules still see the full path.
for (const c of [
  { label: "Codex patch: relative import missing .js", source: 'import { a } from "./a";\n', expect: "block" },
  { label: "Codex patch: relative import with .js", source: 'import { a } from "./a.js";\n', expect: "allow" },
]) {
  writeFileSync(join(scratch, "src", "patched.ts"), c.source);
  const res = spawnSync("node", [CONVENTIONS], {
    input: JSON.stringify({
      turn_id: "t",
      cwd: scratch,
      tool_name: "apply_patch",
      tool_input: { command: "*** Begin Patch\n*** Update File: src/patched.ts\n*** End Patch" },
    }),
    encoding: "utf8",
    env: { ...process.env, AGENTIC_CONFIG: fixtureConfig },
  });
  report(verdict(res) === c.expect, c.label, c.expect, verdict(res));
  extraCases += 1;
}

// --- guard-protected-paths.mjs ------------------------------------------------
const pathCases = [
  { label: "writing the live env file", file: DOTENV, expect: "block" },
  { label: "writing the env template", file: `${DOTENV}.example`, expect: "allow" },
  { label: "writing build output", file: "/repo/dist/app.js", expect: "block" },
  { label: "writing source", file: "/repo/src/app.ts", expect: "allow" },
  { label: "env file by a Windows path", file: `D:${BS}repo${BS}src${BS}${DOTENV}`, expect: "block" },
  { label: "env template by a Windows path", file: `D:${BS}repo${BS}${DOTENV}.example`, expect: "allow" },
  { label: "writing .NET build output", file: `D:${BS}repo${BS}src${BS}backend${BS}Source${BS}obj${BS}x.cs`, expect: "block" },
  { label: "writing Next.js build output", file: "/repo/src/frontend/web/.next/server/app.js", expect: "block" },
  { label: "writing per-env appsettings", file: `/repo/src/backend/Source/${DEV_SETTINGS}`, expect: "block" },
  { label: "writing base appsettings.json", file: "/repo/src/backend/Source/appsettings.json", expect: "allow" },
  { label: "writing a template's build output", file: "/repo/src/user-facing/backend/Source/bin/Debug/x.dll", expect: "block" },
  { label: "writing a template's source", file: "/repo/src/user-facing/backend/Source/Program.cs", expect: "allow" },
  { label: "a folder merely named like binary", file: "/repo/src/binaries/readme.md", expect: "allow" },
  // Every dotenv file is a secret, not only `.env` and `.env.local`.
  { label: "writing .env.production", file: `/repo/${DOTENV}.production`, expect: "block" },
  { label: "writing a dotted env template", file: `/repo/${DOTENV}.production.example`, expect: "allow" },
  { label: "writing the env file in upper case", file: `D:${BS}repo${BS}${DOTENV.toUpperCase()}`, expect: "block" },
  { label: "writing the env file by its stream", file: `D:${BS}repo${BS}${DOTENV}::$DATA`, expect: "block" },
];

for (const c of pathCases) {
  const res = spawnSync("node", [PATHS_GUARD], {
    input: JSON.stringify({ tool_input: { file_path: c.file } }),
    encoding: "utf8",
  });
  const actual = verdict(res);
  report(actual === c.expect, c.label, c.expect, actual);
  const codex = verdict(spawnSync("node", [PATHS_GUARD], { input: JSON.stringify(codexPatch(c.file)), encoding: "utf8" }));
  report(codex === c.expect, `[codex] ${c.label}`, c.expect, codex);
  for (const [tool, input] of [
    ["write", { path: c.file, content: "x" }],
    ["edit", { path: c.file, oldString: "a", newString: "b" }],
    ["patch", { patchText: `*** Begin Patch\n*** Add File: ${c.file}\n+x\n*** End Patch` }],
  ]) {
    const opencode = await viaOpenCode({ tool, input });
    report(opencode === c.expect, `[opencode ${tool}] ${c.label}`, c.expect, opencode);
  }
  extraCases += 4;
}

// --- guard-secret-reads.mjs ----------------------------------------------------
// The Read tool and Grep reach files the shell guard refuses to cat. Same list of secrets.
const READS_GUARD = join(HOOKS_DIR, "guard-secret-reads.mjs");
const readCases = [
  { label: "Read the live env file", tool: "Read", input: { file_path: `D:${BS}repo${BS}${DOTENV}` }, expect: "block" },
  { label: "Read .env.production", tool: "Read", input: { file_path: `/repo/${DOTENV}.production` }, expect: "block" },
  { label: "Read the env template", tool: "Read", input: { file_path: `/repo/${DOTENV}.example` }, expect: "allow" },
  { label: "Read per-env appsettings", tool: "Read", input: { file_path: `/repo/src/backend/Source/${DEV_SETTINGS}` }, expect: "block" },
  { label: "Read base appsettings.json", tool: "Read", input: { file_path: "/repo/src/backend/Source/appsettings.json" }, expect: "allow" },
  { label: "Grep inside the env file", tool: "Grep", input: { pattern: "KEY", path: `/repo/${DOTENV}` }, expect: "block" },
  { label: "Grep across a directory", tool: "Grep", input: { pattern: "KEY", path: "/repo/src", glob: "*.json" }, expect: "allow" },
  { label: "Read an ordinary source file", tool: "Read", input: { file_path: "/repo/src/environment.ts" }, expect: "allow" },
];
for (const c of readCases) {
  const res = spawnSync("node", [READS_GUARD], {
    input: JSON.stringify({ tool_name: c.tool, tool_input: c.input }),
    encoding: "utf8",
  });
  const actual = verdict(res);
  report(actual === c.expect, c.label, c.expect, actual);
  const event =
    c.tool === "Read"
      ? { tool: "read", input: { path: c.input.file_path } }
      : { tool: "grep", input: { pattern: c.input.pattern, path: c.input.path, ...(c.input.glob ? { include: c.input.glob } : {}) } };
  const opencode = await viaOpenCode(event);
  report(opencode === c.expect, `[opencode] ${c.label}`, c.expect, opencode);
  extraCases += 1;
}
extraCases += readCases.length;

// Every spelling Windows opens one of these files by, against the one list both path guards read.
{
  const { secretRuleFor } = await import("./secret-paths.mjs");
  const UPPER = DOTENV.toUpperCase();
  for (const [file, expect] of [
    [UPPER, "block"],
    [`/repo/${UPPER}.Local`, "block"],
    [`/repo/${UPPER}.EXAMPLE`, "allow"],
    [`${DOTENV}.`, "block"],
    [`D:${BS}repo${BS}${DOTENV}. .`, "block"],
    [`${DOTENV}.local `, "block"],
    [`${DOTENV}.example.`, "allow"],
    [`${DOTENV}::$DATA`, "block"],
    [`${DOTENV}:x.example`, "block"],
    [`${DOTENV}.example::$DATA`, "allow"],
    [`C:${DOTENV}`, "block"],
    [`/r/C:${DOTENV}`, "block"], // as the adapter joins a drive-relative path to its folder
    [`C:${DOTENV}.example`, "allow"],
    [`${BS}${BS}?${BS}C:${BS}repo${BS}${DOTENV}`, "block"],
    [`${BS}${BS}host${BS}share${BS}${DOTENV}`, "block"],
    [`/repo/${DOTENV}/x/..`, "block"],
    [`/repo/${DOTENV}/`, "block"],
    [`/repo/${DEV_SETTINGS}.`, "block"],
    [`/repo/${DEV_SETTINGS}::$DATA`, "block"],
    ["/repo/appsettings.json::$DATA", "allow"],
    ["/repo/ENV~1", "block"],
    ["/repo/env~2.loc", "block"],
    ["/repo/ENV~1.EXA", "allow"],
    ["/repo/APPSET~1.JSO", "block"],
    ["/repo/ENVPRO~1.LOC", "block"],
    ["/repo/ENVPRO~1.EXA", "allow"],
    ["/repo/AP12AB~1.JSO", "block"],
    ["/repo/EN12AB~1.LOC", "block"],
    ["/repo/APPLIC~1.JSO", "allow"],
    ["/repo/venv~1", "allow"],
    ["/repo/environment.ts", "allow"],
    [`/repo/${DOTENV}rc`, "allow"],
    ["C:/repo/src/a.ts", "allow"],
    ["", "allow"],
  ]) {
    const actual = secretRuleFor(file) ? "block" : "allow";
    report(actual === expect, `secret path: '${file}'`, expect, actual);
    extraCases += 1;
  }
}

// OpenCode routing beyond the guards' own rules: a denied MCP tool is refused before any guard,
// any other MCP tool and the tools that touch no file pass; a glob aimed at the secrets is refused;
// the conventions hook follows an edit only.
for (const c of [
  { label: "opencode: a denied redis tool", event: { tool: "redis_set", input: { key: "k", value: "v" } }, expect: "block" },
  { label: "opencode: a redis read tool", event: { tool: "redis_get", input: { key: "k" } }, expect: "allow" },
  { label: "opencode: a denied redis tool carrying a path", event: { tool: "redis_json_set", input: { name: "a", path: "$", value: 1 } }, expect: "block" },
  { label: "opencode: a redis read tool carrying a path", event: { tool: "redis_json_get", input: { name: "a", path: "$" } }, expect: "allow" },
  // Listing names shows no contents; Claude Code's Glob is not refused either.
  { label: "opencode: glob listing env file names", event: { tool: "glob", input: { pattern: "**/.env*" } }, expect: "allow" },
  { label: "opencode: glob over source", event: { tool: "glob", input: { pattern: "src/**/*.ts" } }, expect: "allow" },
  { label: "opencode: grep filtered to appsettings", event: { tool: "grep", input: { pattern: "Key", include: "appsettings.Development.json" } }, expect: "block" },
  { label: "opencode: read of lower-case appsettings", event: { tool: "read", input: { path: "src/appsettings.development.json" } }, expect: "block" },
  { label: "opencode: a skill", event: { tool: "skill", input: { id: "commit" } }, expect: "allow" },
  { label: "opencode: an image written over a generated copy", event: { tool: "generate_image", input: { prompt: "x", path: ".codex/agents/x.toml" } }, expect: "block" },
  { label: "opencode: an image written to the assets", event: { tool: "generate_image", input: { prompt: "x", path: "public/a.png" } }, expect: "allow" },
  { label: "opencode: listing build output", event: { tool: "list", input: { path: "src/bin" } }, expect: "allow" },
]) {
  const actual = await viaOpenCode(c.event);
  report(actual === c.expect, c.label, c.expect, actual);
  extraCases += 1;
}
// With the config unread, every MCP tool is refused, whatever it carries; OpenCode's own are not.
{
  const { routeToolCall } = await import("./lib/opencode-route.mjs");
  const refused = (event) => (routeToolCall(event, { cwd: "/repo", deniedMcpTools: null }).refusal ? "block" : "allow");
  for (const [label, event, expect] of [
    ["opencode, config unread: an MCP tool carrying a path", { tool: "redis_json_set", input: { path: "$" } }, "block"],
    ["opencode, config unread: a plain MCP tool", { tool: "redis_get", input: { key: "k" } }, "block"],
    ["opencode, config unread: its own read tool", { tool: "read", input: { path: "a.ts" } }, "allow"],
  ]) {
    const actual = refused(event);
    report(actual === expect, label, expect, actual);
    extraCases += 1;
  }
}
{
  const afterEdit = afterEditHooks({ tool: "edit", input: { path: "a.ts" } }, { cwd: "/repo" }).hooks.join();
  const afterShell = afterEditHooks({ tool: "shell", input: { command: "ls" } }, { cwd: "/repo" }).hooks.join();
  report(afterEdit === "project-conventions.mjs" && afterShell === "", "opencode: conventions after an edit only", "edit only", `${afterEdit}|${afterShell}`);
  extraCases += 1;
}

// The plugin's other two hooks: the conventions after an edit (a break is thrown back, the edit
// stands), and the session-start text, added once per session.
if (OPENCODE_ENABLED) {
  const hooks = await openCodePlugin(scratch);
  const broken = join(scratch, "src", "plugin-after.ts");
  mkdirSync(dirname(broken), { recursive: true });
  writeFileSync(broken, 'import { config } from "./config";\n');
  const clean = join(scratch, "src", "plugin-after-ok.ts");
  writeFileSync(clean, 'import { config } from "./config.js";\n');
  const after = async (event) => {
    try {
      await withEnv({ AGENTIC_CONFIG: fixtureConfig }, () => hooks["tool.execute.after"](event));
      return "allow";
    } catch (err) {
      return /^The edit was made, but:/.test(err.message) ? "block" : `other (${err.message})`;
    }
  };
  for (const [label, event, expect] of [
    ["opencode: an edit breaking a convention", { tool: "edit", input: { path: broken } }, "block"],
    ["opencode: an edit keeping the conventions", { tool: "edit", input: { path: clean } }, "allow"],
    ["opencode: no conventions after a shell call", { tool: "shell", input: { command: "ls" } }, "allow"],
  ]) {
    const actual = await after(event);
    report(actual === expect, label, expect, actual);
    extraCases += 1;
  }
  const session = (id) => {
    const event = { sessionID: id, system: [] };
    hooks["session.context"](event);
    return event.system;
  };
  const first = session("s1");
  const again = session("s1");
  const text = first[0]?.text ?? "";
  const ok = first.length === 1 && first[0].type === "text" && /^## /.test(text) && again.length === 1 && again[0].text === text;
  report(ok, "opencode: session-start text in each session's context", "one text block", ok ? "one text block" : JSON.stringify(first).slice(0, 80));
  extraCases += 1;
  // The shell hook is registered and runs; whether it sets GH_TOKEN depends on the machine's
  // chosen account, so only its shape is asserted (scripts/tests/agent-launch.test.mjs holds the rest).
  // The value is never printed.
  const shellEvent = { command: "true", cwd: "/repo", env: { KEEP: "1" } };
  let shellOk;
  try {
    await hooks["shell.create.before"](shellEvent);
    const t = shellEvent.env.GH_TOKEN;
    shellOk = shellEvent.env.KEEP === "1" && (t === undefined || /^[A-Za-z0-9_]+$/.test(t));
  } catch {
    shellOk = false;
  }
  report(shellOk, "opencode: each shell gets the chosen account's GH_TOKEN, or none", "set or untouched", shellOk ? "set or untouched" : "broken");
  extraCases += 1;
  // The token is a convenience: an OpenCode without the shell hook, or one whose shell hook
  // throws, must still load the plugin with every guard in place.
  for (const [label, shell] of [
    ["no shell hook", undefined],
    [
      "a shell hook that throws",
      {
        hook: async () => {
          throw new Error("shell hook gone");
        },
      },
    ],
  ]) {
    const got = {};
    let verdictText;
    try {
      const record = (scope) => async (name, fn) => {
        got[`${scope}.${name}`] = fn;
      };
      await efnGuards.setup({ location: { directory: "/repo" }, tool: { hook: record("tool") }, session: { hook: record("session") }, shell });
      try {
        await got["tool.execute.before"]({ tool: "shell", agent: "build", input: { command: "git push origin HEAD:main" } });
        verdictText = "allow";
      } catch (err) {
        verdictText = /could not run/.test(err.message) ? "crash" : "block";
      }
      if (!got["session.context"]) verdictText = "no session hook";
    } catch (err) {
      verdictText = `setup failed (${err.message})`;
    }
    report(verdictText === "block", `opencode: guards still load with ${label}`, "block", verdictText);
    extraCases += 1;
  }
}

// --- the status line ---------------------------------------------------------------
// It runs on every prompt and imports the engine's config, so a break in either shows as a
// blank or broken prompt line with nothing else noticing.
{
  const res = spawnSync("node", [join(HOOKS_DIR, "..", "statusline.mjs")], { input: "{}", encoding: "utf8" });
  report(res.status === 0 && res.stdout.trim() !== "", "the status line renders", "output", res.status === 0 ? "output" : `exit ${res.status}`);
  extraCases += 1;
}

// --- one adapter, three harnesses ------------------------------------------------
// lib/harness-input.mjs turns Claude Code's, Codex's and OpenCode's payloads into one record.
// The shapes below are the verified ones in specs/multi-harness.md ("Harness formats").
const { normalizeToolCall, patchPaths, resolvePath } = await import("./lib/harness-input.mjs");
const PATCH = [
  "*** Begin Patch",
  `*** Add File: ${DOTENV}`,
  "+KEY=x",
  "*** Update File: src/x.cs",
  "@@",
  "-a",
  "+b",
  "*** End Patch",
].join("\n");
const sameAs = (actual, expected) =>
  Object.entries(expected).every(([k, v]) => JSON.stringify(actual?.[k]) === JSON.stringify(v));
const adapterCases = [
  {
    label: "adapter: Claude Bash",
    input: { tool_name: "Bash", tool_input: { command: "ls" } },
    expect: { harness: "claude", kind: "shell", command: "ls", paths: [] },
  },
  {
    label: "adapter: Claude Write",
    input: { tool_name: "Write", tool_input: { file_path: "/r/a.ts", content: "x" } },
    expect: { harness: "claude", kind: "edit", command: "", paths: ["/r/a.ts"] },
  },
  {
    label: "adapter: Claude Read",
    input: { tool_name: "Read", tool_input: { file_path: "/r/a.ts" } },
    expect: { harness: "claude", kind: "read", paths: ["/r/a.ts"] },
  },
  {
    label: "adapter: Claude Grep glob",
    input: { tool_name: "Grep", tool_input: { pattern: "K", path: "/r", glob: "*.json" } },
    expect: { kind: "search", paths: ["/r"], glob: "*.json" },
  },
  {
    label: "adapter: Claude MCP tool",
    input: { tool_name: "mcp__redis__get", tool_input: { key: "k" } },
    expect: { kind: "mcp", command: "", paths: [] },
  },
  {
    label: "adapter: Codex shell",
    input: { turn_id: "t", cwd: "/r", tool_name: "Bash", tool_input: { command: "ls" } },
    expect: { harness: "codex", kind: "shell", command: "ls", cwd: "/r" },
  },
  {
    label: "adapter: Codex apply_patch, two files",
    input: { turn_id: "t", cwd: "/r", tool_name: "apply_patch", tool_input: { command: PATCH } },
    expect: { harness: "codex", kind: "edit", command: "", paths: [`/r/${DOTENV}`, "/r/src/x.cs"] },
  },
  {
    label: "adapter: Codex subagent's call",
    input: { turn_id: "t", agent_type: "code-reviewer", tool_name: "Bash", tool_input: { command: "ls" } },
    expect: { agent: "code-reviewer" },
  },
  {
    label: "adapter: OpenCode shell",
    input: { harness: "opencode", tool: "shell", agent: "build", input: { command: "ls" } },
    expect: { harness: "opencode", kind: "shell", command: "ls", agent: "build" },
  },
  {
    label: "adapter: OpenCode edit",
    // OpenCode names files relative to the session; its plugin adds the `cwd` the event lacks.
    input: { harness: "opencode", tool: "edit", cwd: "/r", input: { path: "a.ts" } },
    expect: { kind: "edit", paths: ["/r/a.ts"], command: "" },
  },
  {
    label: "adapter: OpenCode patch",
    input: { harness: "opencode", tool: "patch", cwd: "/r", input: { patchText: PATCH } },
    expect: { kind: "edit", paths: [`/r/${DOTENV}`, "/r/src/x.cs"] },
  },
  {
    label: "adapter: OpenCode read",
    input: { harness: "opencode", tool: "read", cwd: "/r", input: { path: "a.ts" } },
    expect: { kind: "read", paths: ["/r/a.ts"] },
  },
  {
    label: "adapter: OpenCode grep include",
    input: { harness: "opencode", tool: "grep", input: { pattern: "K", include: "*.json" } },
    expect: { kind: "search", glob: "*.json" },
  },
  {
    label: "adapter: OpenCode MCP tool",
    input: { harness: "opencode", tool: "redis_get", input: { key: "k" } },
    expect: { kind: "mcp", command: "" },
  },
  // A tool name the table does not know is judged by what it carries, never waved through.
  {
    label: "adapter: OpenCode unknown tool with a command",
    input: { harness: "opencode", tool: "bash", input: { command: "ls" } },
    expect: { kind: "shell", command: "ls" },
  },
  {
    label: "adapter: OpenCode unknown tool with a file",
    input: { harness: "opencode", tool: "multiedit", cwd: "/r", input: { filePath: "a.ts" } },
    expect: { kind: "edit", paths: ["/r/a.ts"] },
  },
  {
    label: "adapter: a patch run through the shell",
    input: { turn_id: "t", cwd: "/r", tool_name: "Bash", tool_input: { command: `apply_patch <<'EOF'\n${PATCH}\nEOF` } },
    expect: { kind: "shell", paths: [`/r/${DOTENV}`, "/r/src/x.cs"] },
  },
  {
    label: "adapter: an indented patch header",
    input: { turn_id: "t", cwd: "/r", tool_name: "apply_patch", tool_input: { command: "*** Begin Patch\n\t*** Update File: a.ts\n*** End Patch" } },
    expect: { paths: ["/r/a.ts"] },
  },
  {
    label: "adapter: an absolute path is kept",
    input: { turn_id: "t", cwd: "/r", tool_name: "apply_patch", tool_input: { command: "*** Update File: /elsewhere/a.ts" } },
    expect: { paths: ["/elsewhere/a.ts"] },
  },
];
for (const c of adapterCases) {
  const actual = normalizeToolCall(JSON.stringify(c.input));
  const ok = sameAs(actual, c.expect);
  report(ok, c.label, JSON.stringify(c.expect), ok ? "same" : JSON.stringify(actual));
}
// The same path whichever platform joins it: Windows' own rules are run here on every machine.
for (const [label, cwd, file, expected] of [
  ["adapter: Windows, a relative path", `D:${BS}repo`, "src/a.ts", "D:/repo/src/a.ts"],
  ["adapter: Windows, a backslashed relative path", `D:${BS}repo`, `src${BS}a.ts`, "D:/repo/src/a.ts"],
  ["adapter: Windows, a drive-less folder", "/r", "a.ts", "/r/a.ts"],
  ["adapter: Windows, an absolute path is kept", "/r", `D:${BS}x${BS}a.ts`, `D:${BS}x${BS}a.ts`],
]) {
  const actual = resolvePath(cwd, file, win32);
  report(actual === expected, label, expected, actual);
  extraCases += 1;
}
// Input that is no tool call is null, which every guard reads as "allow", as before.
for (const [label, raw] of [
  ["adapter: not JSON", "{oops"],
  ["adapter: empty input", ""],
  ["adapter: JSON array", "[]"],
  ["adapter: object with no tool", '{"session_id":"s"}'],
]) {
  const actual = normalizeToolCall(raw);
  report(actual === null, label, "null", JSON.stringify(actual));
}
{
  const ok = JSON.stringify(patchPaths(`*** Update File: a.ts\n*** Move to: b.ts\n*** Delete File: a.ts`)) === '["a.ts","b.ts"]';
  report(ok, "adapter: a move names both ends once", "a.ts,b.ts", ok ? "a.ts,b.ts" : "other");
}
extraCases += adapterCases.length + 5;

// The guards judge those payloads the way they judge Claude Code's.
const harnessCases = [
  {
    label: "Codex apply_patch touching the env file",
    hook: PATHS_GUARD,
    input: { turn_id: "t", cwd: "/r", tool_name: "apply_patch", tool_input: { command: PATCH } },
    expect: "block",
    says: DOTENV,
  },
  {
    label: "Codex apply_patch touching source only",
    hook: PATHS_GUARD,
    input: { turn_id: "t", cwd: "/r", tool_name: "apply_patch", tool_input: { command: "*** Begin Patch\n*** Update File: src/x.cs\n*** End Patch" } },
    expect: "allow",
  },
  {
    label: "Codex apply_patch moving a file into obj/",
    hook: PATHS_GUARD,
    input: { turn_id: "t", tool_name: "apply_patch", tool_input: { command: "*** Begin Patch\n*** Update File: src/x.cs\n*** Move to: src/obj/x.cs\n*** End Patch" } },
    expect: "block",
  },
  {
    label: "Codex apply_patch is no shell command",
    hook: HOOK,
    input: { turn_id: "t", tool_name: "apply_patch", tool_input: { command: `*** Begin Patch\n*** Add File: notes.md\n+git reset --hard\n*** End Patch` } },
    expect: "allow",
  },
  { label: "Codex shell reading the env file", hook: HOOK, input: { turn_id: "t", tool_name: "Bash", tool_input: { command: `cat ${DOTENV}` } }, expect: "block" },
  { label: "Codex shell reading the template", hook: HOOK, input: { turn_id: "t", tool_name: "Bash", tool_input: { command: `cat ${DOTENV}.example` } }, expect: "allow" },
  { label: "OpenCode shell reading the env file", hook: HOOK, input: { harness: "opencode", tool: "shell", input: { command: `cat ${DOTENV}` } }, expect: "block" },
  { label: "OpenCode shell listing files", hook: HOOK, input: { harness: "opencode", tool: "shell", input: { command: "ls -la" } }, expect: "allow" },
  { label: "OpenCode write to the env file", hook: PATHS_GUARD, input: { harness: "opencode", tool: "write", input: { path: `/r/${DOTENV}`, content: "x" } }, expect: "block" },
  { label: "OpenCode write to the template", hook: PATHS_GUARD, input: { harness: "opencode", tool: "write", input: { path: `/r/${DOTENV}.example`, content: "x" } }, expect: "allow" },
  { label: "OpenCode patch touching the env file", hook: PATHS_GUARD, input: { harness: "opencode", tool: "patch", input: { patchText: PATCH } }, expect: "block" },
  { label: "OpenCode edit of build output", hook: PATHS_GUARD, input: { harness: "opencode", tool: "edit", input: { path: "/r/src/backend/Source/bin/x.dll" } }, expect: "block" },
  { label: "OpenCode read of the env file", hook: READS_GUARD, input: { harness: "opencode", tool: "read", cwd: "/r", input: { path: DOTENV } }, expect: "block" },
  { label: "OpenCode read of source", hook: READS_GUARD, input: { harness: "opencode", tool: "read", cwd: "/r", input: { path: "src/app.ts" } }, expect: "allow" },
  // Renamed or unknown tools are judged by what they carry.
  { label: "OpenCode unknown tool with a patch", hook: PATHS_GUARD, input: { harness: "opencode", tool: "apply_patch", input: { patchText: PATCH } }, expect: "block" },
  { label: "OpenCode unknown tool, source patch", hook: PATHS_GUARD, input: { harness: "opencode", tool: "apply_patch", input: { patchText: "*** Update File: src/x.cs" } }, expect: "allow" },
  { label: "OpenCode write by filePath", hook: PATHS_GUARD, input: { harness: "opencode", tool: "write", input: { filePath: `/r/${DOTENV}` } }, expect: "block" },
  { label: "OpenCode bash alias reading env", hook: HOOK, input: { harness: "opencode", tool: "bash", input: { command: `cat ${DOTENV}` } }, expect: "block" },
  { label: "OpenCode bash alias listing", hook: HOOK, input: { harness: "opencode", tool: "bash", input: { command: "ls" } }, expect: "allow" },
  // A patch header a trimming parser would apply is read too.
  {
    label: "Codex shell, inline patch adding the env file",
    hook: PATHS_GUARD,
    input: { turn_id: "t", cwd: "/r", tool_name: "Bash", tool_input: { command: `apply_patch <<'EOF'\n*** Begin Patch\n*** Add File: ${DOTENV}.local\n+K=1\n*** End Patch\nEOF` } },
    expect: "block",
  },
  {
    label: "Codex shell, inline patch adding a note",
    hook: PATHS_GUARD,
    input: { turn_id: "t", cwd: "/r", tool_name: "Bash", tool_input: { command: "apply_patch <<'EOF'\n*** Begin Patch\n*** Add File: notes/a.txt\n+x\n*** End Patch\nEOF" } },
    expect: "allow",
  },
  { label: "Codex patch, indented env header", hook: PATHS_GUARD, input: { turn_id: "t", tool_name: "apply_patch", tool_input: { command: `*** Begin Patch\n  *** Add File: ${DOTENV}\n+K=1\n*** End Patch` } }, expect: "block" },
  { label: "Codex patch, indented source header", hook: PATHS_GUARD, input: { turn_id: "t", tool_name: "apply_patch", tool_input: { command: "*** Begin Patch\n  *** Add File: src/a.ts\n+x\n*** End Patch" } }, expect: "allow" },
  // A patch handed to the shell: its body is a heredoc the shell guard drops, so the path guard reads it.
  { label: "patch through the shell, env file", hook: PATHS_GUARD, input: { turn_id: "t", tool_name: "Bash", tool_input: { command: `apply_patch <<'EOF'\n*** Begin Patch\n*** Add File: ${DOTENV}\n+K=1\n*** End Patch\nEOF` } }, expect: "block" },
  { label: "patch through the shell, source", hook: PATHS_GUARD, input: { turn_id: "t", tool_name: "Bash", tool_input: { command: "apply_patch <<'EOF'\n*** Begin Patch\n*** Add File: src/a.ts\n+x\n*** End Patch\nEOF" } }, expect: "allow" },
  { label: "OpenCode grep inside the env file", hook: READS_GUARD, input: { harness: "opencode", tool: "grep", input: { pattern: "K", path: `/r/${DOTENV}` } }, expect: "block" },
  { label: "OpenCode grep including env files", hook: READS_GUARD, input: { harness: "opencode", tool: "grep", input: { pattern: "K", path: "/r", include: `${DOTENV}*` } }, expect: "block" },
  { label: "OpenCode grep including json", hook: READS_GUARD, input: { harness: "opencode", tool: "grep", input: { pattern: "K", path: "/r", include: "*.json" } }, expect: "allow" },
  // A search filter can name the secret files without naming any one of them.
  { label: "Grep glob over env files", hook: READS_GUARD, input: { tool_name: "Grep", tool_input: { pattern: "K", path: "/r", glob: `${DOTENV}*` } }, expect: "block" },
  { label: "Grep glob over per-env appsettings", hook: READS_GUARD, input: { tool_name: "Grep", tool_input: { pattern: "K", path: "/r", glob: "appsettings.*.json" } }, expect: "block" },
  { label: "Grep glob over base appsettings", hook: READS_GUARD, input: { tool_name: "Grep", tool_input: { pattern: "K", path: "/r", glob: "appsettings.json" } }, expect: "allow" },
  { label: "Grep glob naming env in braces", hook: READS_GUARD, input: { tool_name: "Grep", tool_input: { pattern: "K", path: "/r", glob: `{${DOTENV},*.ts}` } }, expect: "block" },
  { label: "Grep glob with braces over code", hook: READS_GUARD, input: { tool_name: "Grep", tool_input: { pattern: "K", path: "/r", glob: "*.{json,ts}" } }, expect: "allow" },
  { label: "Grep glob with a character class", hook: READS_GUARD, input: { tool_name: "Grep", tool_input: { pattern: "K", path: "/r", glob: ".e[n]v" } }, expect: "block" },
  { label: "Grep glob ?env", hook: READS_GUARD, input: { tool_name: "Grep", tool_input: { pattern: "K", path: "/r", glob: "?env" } }, expect: "block" },
  { label: "Grep glob appsettings.D*", hook: READS_GUARD, input: { tool_name: "Grep", tool_input: { pattern: "K", path: "/r", glob: "appsettings.D*" } }, expect: "block" },
  { label: "Grep glob *.Development.json", hook: READS_GUARD, input: { tool_name: "Grep", tool_input: { pattern: "K", path: "/r", glob: "*.Development.json" } }, expect: "block" },
  { label: "Grep glob * is a broad search", hook: READS_GUARD, input: { tool_name: "Grep", tool_input: { pattern: "K", path: "/r", glob: "*" } }, expect: "allow" },
  { label: "Grep glob negating env files", hook: READS_GUARD, input: { tool_name: "Grep", tool_input: { pattern: "K", path: "/r", glob: `!${DOTENV}*` } }, expect: "allow" },
  // A filter built to expand past any budget is refused at once, not expanded until the hook times out.
  { label: "Grep glob brace bomb", hook: READS_GUARD, input: { tool_name: "Grep", tool_input: { pattern: "K", path: "/r", glob: Array.from({ length: 5 }, () => `{${Array.from({ length: 64 }, (_, i) => `a${i}`).join(",")}}`).join("") + DOTENV } }, expect: "block", within: 5000 },
  { label: "Grep glob over env templates", hook: READS_GUARD, input: { tool_name: "Grep", tool_input: { pattern: "K", path: "/r", glob: `${DOTENV}.example` } }, expect: "allow" },
  // Every path a call names is checked, whatever the tool: an MCP filesystem read is still a read.
  { label: "MCP tool naming the env file", hook: READS_GUARD, input: { tool_name: "mcp__x__y", tool_input: { path: `/r/${DOTENV}` } }, expect: "block" },
  { label: "MCP tool naming source", hook: READS_GUARD, input: { tool_name: "mcp__x__y", tool_input: { path: "/r/src/a.ts" } }, expect: "allow" },
  { label: "no tool name, a command and an env file", hook: READS_GUARD, input: { tool_input: { command: "x", file_path: `/r/${DOTENV}` } }, expect: "block" },
  // Malformed input still lets the call through, as it always did.
  { label: "malformed input: shell guard", hook: HOOK, raw: "{oops", expect: "allow" },
  { label: "malformed input: path guard", hook: PATHS_GUARD, raw: "{oops", expect: "allow" },
  { label: "malformed input: read guard", hook: READS_GUARD, raw: "{oops", expect: "allow" },
  { label: "malformed input: conventions", hook: CONVENTIONS, raw: "{oops", expect: "allow" },
];
for (const c of harnessCases) {
  const started = Date.now();
  const res = spawnSync("node", [c.hook], { input: c.raw ?? JSON.stringify(c.input), encoding: "utf8", timeout: 30000 });
  let actual = verdict(res);
  if (actual === "block" && c.says && !res.stderr.includes(c.says)) actual = "block (wrong path named)";
  if (c.within && Date.now() - started > c.within) actual = `${actual} (took ${Date.now() - started}ms)`;
  report(actual === c.expect, c.label, c.expect, actual);
}
extraCases += harnessCases.length;

// A `hooks.protectedPaths` rule is written against the full path, as Claude Code gives it. A
// Codex patch names its files relative to `cwd`; the adapter resolves them so the rule still holds.
{
  const protectedConfig = join(mkdtempSync(join(tmpdir(), "hooktest-protected-")), "agentic.config.json");
  writeFileSync(protectedConfig, JSON.stringify({ hooks: { protectedPaths: ["/\\.codex/"] } }));
  for (const c of [
    { label: "protectedPaths: Codex patch, relative path", file: ".codex/agents/x.toml", expect: "block" },
    { label: "protectedPaths: Codex patch, neighbour", file: "codex-notes/x.toml", expect: "allow" },
  ]) {
    const res = spawnSync("node", [PATHS_GUARD], {
      input: JSON.stringify({ turn_id: "t", cwd: "/r", tool_name: "apply_patch", tool_input: { command: `*** Begin Patch\n*** Add File: ${c.file}\n+x\n*** End Patch` } }),
      encoding: "utf8",
      env: { ...process.env, AGENTIC_CONFIG: protectedConfig },
    });
    report(verdict(res) === c.expect, c.label, c.expect, verdict(res));
    extraCases += 1;
  }
}

// --- what a subagent may not do (lib/agent-access.mjs) ----------------------------------
// Codex cannot narrow a subagent from its agent file, so the path guard refuses a read-only
// subagent's edits (not a shell write, which command text cannot show), and holds each subagent to
// the browser tools its agent file lists. The lists come from
// .agents-sync.json, written by pnpm agents:sync from .claude/agents.
const { agentRefusal } = await import("./lib/agent-access.mjs");
const ACCESS = { subagents: ["reviewer", "engineer", "qa"], readOnly: ["reviewer", "qa"], playwright: { qa: ["browser_navigate", "browser_click"] } };
const CODEX_EDIT = (agent) => ({ harness: "codex", kind: "edit", tool: "apply_patch", command: "", paths: ["/r/src/a.ts"], agent });
const agentCases = [
  { label: "agent: read-only subagent patching", call: CODEX_EDIT("reviewer"), expect: "block" },
  { label: "agent: engineer subagent patching", call: CODEX_EDIT("engineer"), expect: "allow" },
  { label: "agent: main session patching", call: CODEX_EDIT(""), expect: "allow" },
  { label: "agent: read-only, a patch via the shell", call: { kind: "shell", tool: "Bash", command: "apply_patch", paths: ["/r/a.ts"], agent: "reviewer" }, expect: "block" },
  { label: "agent: read-only, a plain shell command", call: { kind: "shell", tool: "Bash", command: "git diff", paths: [], agent: "reviewer" }, expect: "allow" },
  { label: "agent: browser from a non-browser agent", call: { kind: "mcp", tool: "mcp__playwright__browser_navigate", paths: [], agent: "engineer" }, expect: "block" },
  { label: "agent: browser from OpenCode, no-browser", call: { kind: "mcp", tool: "playwright_browser_click", paths: [], agent: "reviewer" }, expect: "block" },
  { label: "agent: browser from the QA agent", call: { kind: "mcp", tool: "mcp__playwright__browser_navigate", paths: [], agent: "qa" }, expect: "allow" },
  { label: "agent: QA, a browser tool it lacks", call: { kind: "mcp", tool: "mcp__playwright__browser_evaluate", paths: [], agent: "qa" }, expect: "block" },
  { label: "agent: QA in OpenCode, a tool it lists", call: { kind: "mcp", tool: "playwright_browser_click", paths: [], agent: "qa" }, expect: "allow" },
  { label: "agent: QA in OpenCode, a tool it lacks", call: { kind: "mcp", tool: "playwright_browser_file_upload", paths: [], agent: "qa" }, expect: "block" },
  { label: "agent: read-only, a file-naming MCP tool", call: { kind: "mcp", tool: "mcp__fs__write_file", paths: ["/r/a.ts"], agent: "reviewer" }, expect: "block" },
  { label: "agent: read-only, an unknown file tool", call: { kind: "other", tool: "NewWriter", paths: ["/r/a.ts"], agent: "reviewer" }, expect: "block" },
  { label: "agent: read-only, a read of a file", call: { kind: "read", tool: "Read", paths: ["/r/a.ts"], agent: "reviewer" }, expect: "allow" },
  { label: "agent: browser from the main session", call: { kind: "mcp", tool: "mcp__playwright__browser_navigate", paths: [], agent: "" }, expect: "allow" },
  { label: "agent: browser from OpenCode's build", call: { kind: "mcp", tool: "playwright_browser_click", paths: [], agent: "build" }, expect: "allow" },
  { label: "agent: another MCP tool, no-browser agent", call: { kind: "mcp", tool: "mcp__redis__get", paths: [], agent: "engineer" }, expect: "allow" },
];
for (const c of agentCases) {
  const actual = agentRefusal(c.call, ACCESS) ? "block" : "allow";
  report(actual === c.expect, c.label, c.expect, actual);
}
extraCases += agentCases.length;

// The same through the guard, against the lists `pnpm agents:sync` wrote for this repository.
const syncedAgents = (() => {
  try {
    return JSON.parse(readFileSync(join(HOOKS_DIR, "..", "..", ".agents-sync.json"), "utf8")).agents;
  } catch {
    return null;
  }
})();
if (syncedAgents?.readOnly?.length && syncedAgents.subagents.some((a) => !syncedAgents.readOnly.includes(a))) {
  const reader = syncedAgents.readOnly[0];
  const writer = syncedAgents.subagents.find((a) => !syncedAgents.readOnly.includes(a));
  for (const c of [
    { label: `guard: ${reader} may not patch`, agent: reader, expect: "block" },
    { label: `guard: ${writer} may patch`, agent: writer, expect: "allow" },
  ]) {
    const res = spawnSync("node", [PATHS_GUARD], {
      input: JSON.stringify({ turn_id: "t", cwd: "/r", agent_type: c.agent, tool_name: "apply_patch", tool_input: { command: "*** Begin Patch\n*** Update File: src/a.ts\n*** End Patch" } }),
      encoding: "utf8",
    });
    report(verdict(res) === c.expect, c.label, c.expect, verdict(res));
    extraCases += 1;
  }
}

// A generated copy names its source when a hand edit is refused; the source itself is editable.
for (const c of [
  { label: "generated copy: Codex agent", file: "/r/.codex/agents/code-reviewer.toml", expect: "block", says: "pnpm agents:sync" },
  { label: "generated copy: a mirrored skill", file: "/r/.agents/skills/commit/SKILL.md", expect: "block", says: "pnpm agents:sync" },
  { label: "generated copy: its source", file: "/r/.claude/agents/code-reviewer.md", expect: "allow" },
  { label: "generated config: Codex config.toml", file: "/r/.codex/config.toml", expect: "block", says: "pnpm agents:sync" },
  { label: "generated config: opencode.json", file: "/r/opencode.json", expect: "block", says: "pnpm agents:sync" },
  { label: "generated config: Codex rules", file: "/r/.codex/rules/project.rules", expect: "block", says: "pnpm agents:sync" },
  { label: "generated copy: a neighbouring file", file: "/r/.codex/notes.md", expect: "allow" },
  { label: "generated file: the sync manifest", file: "/r/.agents-sync.json", expect: "block", says: "pnpm agents:sync" },
  { label: "generated file: Codex hooks.json", file: "/r/.codex/hooks.json", expect: "block", says: "pnpm agents:sync" },
  { label: "generated file: the OpenCode plugin", file: "/r/.opencode/plugins/efn-guards.js", expect: "block", says: "pnpm agents:sync" },
  { label: "generated file: another OpenCode plugin", file: "/r/.opencode/plugins/mine.js", expect: "allow" },
  { label: "generated file: the Codex hooks' source", file: "/r/scripts/agents/harness-files/codex/hooks.json", expect: "allow" },
  { label: "generated config: a lookalike name", file: "/r/docs/opencode.json.md", expect: "allow" },
]) {
  const res = spawnSync("node", [PATHS_GUARD], { input: JSON.stringify({ tool_input: { file_path: c.file } }), encoding: "utf8" });
  let actual = verdict(res);
  if (actual === "block" && c.says && !res.stderr.includes(c.says)) actual = "block (no pointer to the source)";
  report(actual === c.expect, c.label, c.expect, actual);
  extraCases += 1;
}

// Reading changes nothing: the path guard holds only a call that may write to its rules.
for (const c of [
  { label: "path guard: OpenCode read under bin/", input: { harness: "opencode", tool: "read", input: { path: "/r/src/bin/x.dll" } }, expect: "allow" },
  { label: "path guard: OpenCode edit under bin/", input: { harness: "opencode", tool: "edit", input: { path: "/r/src/bin/x.dll" } }, expect: "block" },
]) {
  const res = spawnSync("node", [PATHS_GUARD], { input: JSON.stringify(c.input), encoding: "utf8" });
  report(verdict(res) === c.expect, c.label, c.expect, verdict(res));
  extraCases += 1;
}

// --- a config that does not parse ----------------------------------------------
// Every guard but the secret-reads one imports the config. If parsing it failing ended the
// hook with any status but 2, one stray comma in agentic.config.json would switch them off.
// --- .codex/hooks.json, as Codex runs it -----------------------------------------
// Every PreToolUse hook whose matcher takes the tool runs, through a shell, in the session's
// folder; any exit 2 refuses the call. So the wiring is tested, not only each guard on its own.
// Its commands are POSIX shell (`$(git rev-parse …)`), so this part runs where `sh` is the shell.
if (!CODEX_ENABLED) console.log("SKIP  .codex/hooks.json: Codex is not enabled (harnesses.enabled)");
if (process.platform !== "win32" && CODEX_ENABLED) {
  const REPO_ROOT = join(HOOKS_DIR, "..", "..");
  const codexHooks = JSON.parse(readFileSync(join(REPO_ROOT, ".codex", "hooks.json"), "utf8")).hooks;
  const runCodexHooks = (payload, cwd = REPO_ROOT) => {
    const hooks = codexHooks.PreToolUse.filter((h) => new RegExp(h.matcher).test(payload.tool_name)).flatMap((h) => h.hooks);
    if (hooks.length === 0) return "allow (no hook)";
    for (const h of hooks) {
      const res = spawnSync("sh", ["-c", h.command], { cwd, input: JSON.stringify(payload), encoding: "utf8" });
      if (res.status === 2) return "block";
      if (res.status !== 0) return `crash (exit ${res.status})`;
    }
    return "allow";
  };
  const inlinePatch = (file) => `apply_patch <<'EOF'\n*** Begin Patch\n*** Add File: ${file}\n+x\n*** End Patch\nEOF`;
  const notARepo = mkdtempSync(join(tmpdir(), "hooktest-norepo-"));
  for (const c of [
    { label: "codex hooks: reading the env file", payload: codexShell(`cat ${DOTENV}`, REPO_ROOT), expect: "block" },
    { label: "codex hooks: reading its template", payload: codexShell(`cat ${DOTENV}.example`, REPO_ROOT), expect: "allow" },
    { label: "codex hooks: shell patch adding the env file", payload: codexShell(inlinePatch(`${DOTENV}.local`), REPO_ROOT), expect: "block" },
    { label: "codex hooks: shell patch adding build output", payload: codexShell(inlinePatch("src/x/bin/a.txt"), REPO_ROOT), expect: "block" },
    { label: "codex hooks: shell patch adding a note", payload: codexShell(inlinePatch("notes/a.txt"), REPO_ROOT), expect: "allow" },
    { label: "codex hooks: patch tool adding the env file", payload: { ...codexPatch(`${DOTENV}.local`), cwd: REPO_ROOT }, expect: "block" },
    { label: "codex hooks: patch tool adding a note", payload: { ...codexPatch("notes/a.txt"), cwd: REPO_ROOT }, expect: "allow" },
    {
      label: "codex hooks: a patch hidden after the heredoc",
      payload: codexShell(`${inlinePatch("notes/a.txt")}\ncat p.txt | apply_patch\nEOF`, REPO_ROOT),
      expect: "block",
    },
    {
      label: "codex hooks: an unquoted heredoc patch",
      payload: codexShell("apply_patch <<EOF\n*** Begin Patch\n*** Add File: $(printf .en)v.local\n+X\n*** End Patch\nEOF", REPO_ROOT),
      expect: "block",
    },
    { label: "codex hooks: started outside any repo", payload: codexShell("ls", notARepo), cwd: notARepo, expect: "block" },
  ]) {
    const actual = runCodexHooks(c.payload, c.cwd);
    report(actual === c.expect, c.label, c.expect, actual);
    extraCases += 1;
  }
}

const brokenConfig = join(mkdtempSync(join(tmpdir(), "hook-broken-config-")), "agentic.config.json");
writeFileSync(brokenConfig, '{ "project": { "name": "x", }');
const brokenCases = [
  { label: "broken config: the shell guard still refuses", hook: HOOK, input: { tool_input: { command: `cat ${DOTENV}` } } },
  { label: "broken config: the path guard still refuses", hook: PATHS_GUARD, input: { tool_input: { file_path: `/repo/${DOTENV}` } } },
];
for (const c of brokenCases) {
  const res = spawnSync("node", [c.hook], {
    input: JSON.stringify(c.input),
    encoding: "utf8",
    env: { ...process.env, AGENTIC_CONFIG: brokenConfig },
  });
  report(verdict(res) === "block", c.label, "block", verdict(res));
}
extraCases += brokenCases.length;

console.log("");
if (failures > 0) {
  console.error(`${failures} hook case(s) failed. A guard is not behaving as documented.`);
  process.exit(1);
}
console.log(
  `All ${cases.length + branchCases.length + conventionCases.length + pathCases.length + extraCases} hook cases pass.`,
);
