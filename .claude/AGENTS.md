# .claude — Agent Guide

The agentic layer: what agents are available, what they are allowed to do, and what stops
them. Configuration for Claude Code, checked in so the whole team gets the same behaviour.

| Path | Role | Is |
|------|------|-----|
| `settings.json` | Policy | Permissions, hooks, statusline — shared by everyone |
| `agents/` | **Workforce** | Specialised subagents, one per area of the codebase |
| `commands/` | **Shortcuts** | Slash commands: `/spec` → `/spec-plan` → `/spec-build`, and the other repeatable loops |
| `skills/` | **Procedures** | Loaded on demand, one per fiddly job |
| `hooks/` | **Guards** | What refuses, on every matching tool call |
| `memory/` | **Learning** | Lessons earlier work learned the hard way, read before an unfamiliar change |
| `statusline.mjs` | Display | Branch, tree state, and how many specs are open, in the prompt |

These four directory names are a contract, not a preference: Claude Code finds the agents
because they sit in `agents/`, the skills because they sit in `skills/`. Renaming them does
not rename the framework, it removes it.

`settings.local.json` is gitignored — put personal overrides there, never in `settings.json`.

## The hooks are the real safety net

Documentation asks; hooks enforce. These run regardless of permission mode, which is what
makes a session in any permission mode safe.

| Hook | Blocks |
|------|--------|
| `guard-protected-paths.mjs` | Writes to any `.env*` but a template, to the per-environment `appsettings.*.json`, to build output (`bin/`, `obj/`, `.next/`, `node_modules/`, …), and to anything in `hooks.protectedPaths` — the Codex and OpenCode copies `pnpm agents:sync` writes among them, refused with a pointer to their source. Also what a subagent may not do, for harnesses that cannot narrow one themselves: an edit by a read-only subagent, and a browser tool a subagent's agent file does not list (from `.agents-sync.json`) |
| `guard-secret-reads.mjs` | The Read and Grep tools (and OpenCode's `read`, `grep` and `glob`) opening those same secret files, and a search whose file filter aims at them (`.env*`, `appsettings.*.json`) — `secret-paths.mjs` is the one list both guards read |
| `guard-bash.mjs` | For **both** the Bash and PowerShell tools: reading `.env` or the per-environment appsettings through the shell, `dotnet ef database drop`, dropping a Docker volume, `DROP`/`TRUNCATE`/`DELETE`, `git reset --hard`, `git clean -f`, `git checkout -- .` / `git restore .`, `git stash clear`, `git branch -D` (unless `hooks.allowBranchForceDelete`, and then still for a protected branch or anything but a plain list of names; `-d -f` counts as `-D`), `dotnet ef database update 0`, `find` that deletes or runs a non-read command, `sed -n -i`, an `apply_patch` run through the shell other than with its patch inline, a shell, interpreter or database client started with nothing to run (Codex can type into it unseen), force-push (`-f` bundled or a `+` refspec included), blind `git add -A`, **pushing to the protected branch by any refspec — quoted, wrapped in `sh -c`, or by none, from a checkout of it**, and a push naming no branch after a move, in the same command, that may leave it on a protected branch or somewhere the text does not say (`lib/moved-branches.mjs`), **merging any pull request** (`gh pr merge`, the hosting APIs, `gh api`), a local `git merge` (unless `hooks.allowLocalMerge`, and then still on a team's base branch, or in one command with a move to another branch or folder when in `team` or when it also pushes), in `team` a commit on the base branch, or one made after a move in the same command that may leave it there or somewhere the text does not say, plus every pattern in `hooks.deniedCommands`. git's global options (`-C`, `-c`, `--no-pager`, …) are stripped before the git rules look, and an existence check (`ls`, `test`) excuses only its own segment of a compound command, and only a plain one: no command run inside it, no redirect to the file, and nothing around or after it that takes the names it prints. A name the shell builds (a wildcard, a variable), or one passed on through a file or an earlier `exec` redirect, is not seen, except that a push of a name built whole is judged as one of the current branch and `git branch -D` refuses a built name |
| `project-conventions.mjs` | Nothing — reports the conventions in `hooks.conventions` back to the model after every edit |
| `session-start.mjs` | Nothing — orients a fresh session |
| `gh-account.mjs` | Nothing — exports the token of the developer's chosen account (`git config agentic.githubAccount`, else `project.githubAccount`) as `GH_TOKEN` through `$CLAUDE_ENV_FILE`, so `gh` acts as that account for the session |

Each guard reads its tool call through `hooks/lib/harness-input.mjs`, which turns Claude Code's,
Codex's and OpenCode's payloads into one record (a patch naming several files is refused if any
one is), so a rule is written once whichever harness made the call.

**Codex runs the same guards** through `.codex/hooks.json` (written by hand in
`scripts/agents/harness-files/codex/`, copied into place by `pnpm agents:sync`), once the project is
trusted and the hooks are reviewed in `/hooks`: the shell guard and the path guard for its `Bash`
tool (a patch run through the shell names its files there), the path guard for `apply_patch` and MCP
calls, the conventions after a patch, and the session start. A hook runs in the session's folder and
Codex names no project directory, so each command finds the guards through
`git rev-parse --show-toplevel`, and ends `|| exit 2`: a guard that cannot be found or crashes
refuses the call rather than letting it through. A command runs in its own `workdir`, the payload's
`cwd`, which is where the shell guard reads the branch. Codex reads files with the shell, so the
shell guard is what keeps it from the secret files. It also refuses a shell `apply_patch` whose patch
is not inline, and a shell or interpreter started with nothing to run, since what Codex types into
it later (`write_stdin`) reaches no hook. Limits: a read-only subagent runs in the parent's sandbox,
so a write it makes with a plain shell command (`sed -i`, `>`) is not refused; a command reached
through a variable (`A=apply_patch; $A`) is not seen, and the session rule knows the common shells,
interpreters and database clients, started directly or through `env`, `exec`, `sudo`, `nohup`,
`timeout`, `nice`, `stdbuf`, `setsid`, `docker run` and `docker (compose) exec`, but not every program
that reads its input (`script`, `tmux`, an editor, …). `hook-tests.mjs` sends every shell and path case through a Codex-shaped payload too, and
runs `.codex/hooks.json` itself while Codex is enabled (`harnesses.enabled`; a project that leaves
it off has no such file, and the tests say they skipped it).

**OpenCode runs the same guards** through the plugin `.opencode/plugins/efn-guards.js` (written by hand
in `scripts/agents/harness-files/opencode/plugins/`, copied into place by `pnpm agents:sync`),
which OpenCode loads with no config entry. Before each tool call it asks `hooks/lib/opencode-route.mjs`
which guards judge it (the shell guard and the path guard for `shell`, the path guard for
`edit`/`write`/`patch`, the secret-read guard for `read`/`grep`/`glob`, an MCP tool in
`hooks.deniedMcpTools` refused outright), runs each with the call on stdin and refuses the call on
exit 2 or when a guard cannot run (or hangs past 30 s). A shell call's `workdir` is the folder the
shell guard reads the branch in, as Codex's `cwd` is. After an edit it runs the conventions hook, and
it adds the session-start text to each session's context. `hook-tests.mjs` sets the plugin itself
up with a stub `ctx`, so a plugin that stops loading fails the gate; with OpenCode off (no plugin),
its cases run through `opencode-route.mjs`'s routing alone, and the tests say so. The static `permissions` in `opencode.json` deny the
secret files and build output as a second layer. `hook-tests.mjs` runs every case through that
routing too.

Every hook is a Node script, so it behaves the same under Git Bash, PowerShell and a POSIX
shell, and paths are normalised to forward slashes before a rule sees them — a Windows path
like `D:\repo\.env` is caught exactly as `/repo/.env` is. So are the other spellings Windows opens a
secret file by: `.ENV`, `.env.`, `.env::$DATA`, `C:.env` and the short name `ENV~1`.

`hook-tests.mjs` covers the guards — every rule, both directions — and the gate runs it, so
a hook that throws or has been quietly broadened fails the gate instead of failing silently.

**Every rule carries a block case and a neighbouring allow case.** `cat .env` is blocked and
`cat .env.example` is not; `git push origin HEAD:main` is blocked and
`git push -u origin feat/main-nav` is not. A guard that blocks everything is as useless as
one that blocks nothing, and over-broad regular expressions are how these rules actually
rot. Add both cases when you add a rule.

**Naming a command is not running it.** `guard-bash.mjs` matches the command as text, so three
kinds of text are removed before the rules see it: heredoc bodies, the search pattern given
to `grep`, `rg`, and friends, and the quoted `-m` message of `git commit` or `git tag`.
Writing a document about `docker compose down -v`, grepping for `git merge` and a commit
message that mentions it are all ordinary work. Only that value is dropped — the paths and
flags beside it stay — and only when nothing downstream could run what it prints. A message
holding `$(…)`, a backtick or an escaped quote is kept unless it is one single-quoted string
with no quote, bracket, comment or heredoc before it in the command, and under PowerShell, whose
quoting differs, no message is dropped at all.

## Delegation is the command's duty

`/spec-build`, `/feature` and `/ship` route each change to the agents that own its area: every
department that owns part of the finished diff must see it. The map lives in
`agentic.config.json` under `departments`, `scripts/lib/departments.mjs` reads it, and
`pnpm owes` prints what the working tree's diff owes — the reviewers and the skills.

A green gate proves a change builds and its tests pass; it cannot see a missing permission
check, a prompt that invites the model to invent, or an assertion deleted to make the gate go
green. That is what the reviewers are for.

The set is derived from the **diff**, not the task text — a task that promised not to touch
the schema and did must still answer to the data engineer.

**Design comes before code.** A department with `"phase": "design"` is delegated to *first*,
and returns a brief the engineer builds from. It appears again in the review tier, checking
the built page against what it specified — that repeat is the design closing its own loop,
not a duplicate.

**A page is reviewed by looking at it.** The UI reviewer's review is `"browser": "required"`,
so its last pass opens the changed screen through the Playwright MCP, screenshots it and closes
the browser, or its verdict says `BROWSER: NOT NEEDED — <reason>` in its own words. The app
exists only for that tier: `pnpm stack up` before it, `pnpm stack down` after it. The stack runs
one fixed build, so after a backend fix made while it runs, `pnpm stack up` again: it replaces a
stack whose API no longer matches the source (`scripts/api-fresh.mjs`) rather than reusing it.
The session has one browser, so the UI reviewer goes first and alone. QA has the same tools for
a flow a person clicks through, and uses them only when the change has one.

**Then the order.** Everything that writes finishes before anything that judges; reviewers
sharing a tier run together, at once and in parallel, because they ask unrelated questions. A reviewer
returning CHANGES NEEDED means fix and send it back to that reviewer. A department marked
`always` may name `exceptWhenOnly` paths it has nothing to add to (the code reviewer and
markdown).

## Memory is the only part that changes

Everything else here is static: the agents, the commands, the skills and the guides say the
same thing every time. `memory/lessons/` is written when a change finds a trap the guides do
not mention, and read before an unrelated change in the same area, which is what stops the
same trap being rediscovered. See [`memory/README.md`](memory/README.md) for the contract,
and keep the bar high — a memory full of the obvious buries what is real.

## Rules

- **Adding a guard is cheap; removing one needs a reason.** If a hook blocks something
  legitimate, narrow its rule — do not delete the hook.
- **Keep agent and command files short and specific.** They are read on every invocation;
  prose costs tokens on every task.
- **Every agent definition ends with how to verify its own work.** An agent that cannot say
  what it checked has not finished.
- **Permissions in `settings.json` are for read-only and gate commands, plus `git add` and
  `git commit`.** A local commit is undone with one command, and `guard-bash.mjs` still refuses
  a blind `git add -A` and, in `team`, a commit on the base branch. Anything else that writes,
  pushes, or spawns agents belongs in `ask`, not `allow`.
- **The allow-list is not a safety boundary; the hooks are.** `Bash(cat *)` is allowed
  because prompting for every file read is unusable — which is exactly why `cat .env` has to
  be stopped by `guard-bash.mjs` rather than by a permission entry. When you widen the
  allow-list, ask what the widest command matching it could do, and put the answer in a hook.
