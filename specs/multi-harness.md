Make the agentic layer work in Codex and OpenCode as well as Claude Code
Status: building

Today every part of the agentic layer — instructions, skills, subagents, slash commands, guards,
MCP servers, permissions, session start-up — is wired for Claude Code alone. A developer opening
this repository, or a project generated from it, in Codex CLI or OpenCode gets none of it: no
project guide (Codex reads only `AGENTS.md`), no skills, no reviewers, no spec commands, and above
all **no guards**, so nothing refuses `git reset --hard`, reading `.env` or a push to `main`.

The goal is one agentic layer that three harnesses run. Claude Code's files stay the **single
source** that people edit; the Codex and OpenCode files are **generated** from them by a Node
script, committed, and held in step by the gate. The guards stay one set of Node scripts; each
harness gets a thin adapter that feeds them its own tool-call shape. What a harness cannot do is
written down, not faked.

## Where things stand

Verified on 2026-12-21 against **Codex CLI 0.179.0** and **OpenCode 2.6.6** (the V2 line, installed
by OpenCode's own installer to `~/.opencode/bin`; the npm package `opencode-ai@1.19.6` is the
legacy V1 line and is not targeted). Details and payload samples are under **Harness formats
(verified)** below. A claim marked *(docs)* comes from the harness's documentation or published
config schema and was not exercised by a probe; everything else was observed in a probe run.

| Piece | Claude Code (today) | Codex CLI 0.179 | OpenCode 2.6 |
|---|---|---|---|
| Project guide | `CLAUDE.md` (67 KB) + nested `.claude/CLAUDE.md`, `scripts/CLAUDE.md`, `src/*/frontend/web/CLAUDE.md` | `AGENTS.md` only, one per directory from the repo root **down to the cwd** (a nested guide below the cwd is never read); `AGENTS.override.md`, fallback names *(docs)*; **32 KiB cap, silently truncated**, raised by `project_doc_max_bytes` in `.codex/config.toml` | `AGENTS.md` from the workspace up; nested ones loaded lazily when a file under them is read; `CLAUDE.md` only in a directory with no `AGENTS.md` |
| Skills | `.claude/skills/<name>/SKILL.md` | `.agents/skills/<name>/SKILL.md`, found from the cwd up to the repo root, invoked `$name args` | `.claude/skills`, `.agents/skills`, `.opencode/skills`; one id per directory name, the later source wins (`.agents` over `.claude`) |
| Subagents | `.claude/agents/*.md` (frontmatter `tools`, `model: opus`) | `.codex/agents/<name>.toml` (`name`, `description`, `developer_instructions`; `model` optional *(docs)*). **`sandbox_mode` in an agent file did not restrict it**; per the docs `approval_policy` and `mcp_servers` cannot be set per agent either. Spawned by `agent_type` (hyphens allowed); the spawn's `task_name` must be lowercase letters, digits and underscores | `.opencode/agents/<name>.md`, frontmatter `description`, `mode: subagent`, `permissions` (list of `{action, resource, effect}`); spawned with the `subagent` tool |
| Slash commands | `.claude/commands/*.md` (`$ARGUMENTS`, `allowed-tools`) | none project-scoped: a skill per command (`$spec-plan specs/x.md`) | `.opencode/commands/*.md`, frontmatter `description` (`agent`, `model`, `subagent` optional *(docs)*), `$ARGUMENTS` |
| Guards | `PreToolUse` hooks → `guard-*.mjs`, stdin JSON, exit 2 blocks | `.codex/hooks.json`, same event names and payload shape as Claude Code; exit 2 + stderr blocks. Runs only in a **trusted** project and after the hooks are reviewed in `/hooks` | project plugin `.opencode/plugins/<x>.js` in the **V2 form** (`export default { id, setup(ctx) }`); `ctx.tool.hook("execute.before", e)` sees every tool call (MCP included, and calls a `permissions` rule then denies) and a throw blocks it. **The V2 hook API is not in the published types** |
| Permissions | `permissions.allow/ask/deny` | `.codex/rules/*.rules`, trusted projects only: `prefix_rule(..., decision = "forbidden")` refuses even with approvals bypassed; `allow`/`prompt` and "most restrictive wins" *(docs)* | `permissions` in `opencode.json`: ordered `{action, resource, effect}`, last match wins; actions `shell`, `skill`, `<server>_<tool>` exercised; `read`, `edit` *(docs)* |
| MCP | `.mcp.json` + `enabledMcpjsonServers`; tools `mcp__<server>__<tool>` | `[mcp_servers.<name>]` (`command`, `args`, `disabled_tools`; `cwd`, `env` *(docs)*); tools reach hooks as `mcp__<server>__<tool>` | `mcp.servers.<name>` (`type: "local"`, `command: [...]`, `codemode`); tools are `<server>_<tool>` |
| Session context | `session-start.mjs` stdout | `SessionStart` hook stdout (capped near 2,500 tokens *(docs)*) | plugin `ctx.session.hook("context", e)` pushes onto `e.system` (runs on every model request) |
| `GH_TOKEN` per checkout | `gh-account.mjs` → `$CLAUDE_ENV_FILE` | none: the documented hook outputs *(docs)* include no environment | plugin `ctx.shell.hook("create.before", e)` sets `e.env` for every shell command |
| Status line | `statusline.mjs` | — | — |

## Scope

### 1. One project guide, readable by all three

- `AGENTS.md` becomes the root guide: today's `CLAUDE.md` content minus anything that names a
  Claude-only mechanism, rewritten in harness-neutral words ("delegate to the `code-reviewer`
  subagent", not "use the Agent tool").
- `CLAUDE.md` becomes a short file that imports it (`@AGENTS.md`) and adds only what is
  Claude-specific (status line, `$CLAUDE_ENV_FILE`, `settings.local.json`).
- Nested guides likewise: `AGENTS.md` beside each nested `CLAUDE.md`, the `CLAUDE.md` importing it.
  Codex reads a nested guide only when it is started inside that directory, so the root guide
  names each nested one and when to read it ("before changing `scripts/`, read `scripts/AGENTS.md`").
- **Size:** the root guide is 67 KB, and a generated project's is 52–59 KB, so all of them are past
  Codex's default cap. `.codex/config.toml` raises `project_doc_max_bytes` (to 128 KiB), and the
  guide is trimmed where it repeats what a skill already says (the long Auth/Localization sections
  move behind the `multi-tenancy`/`localization` skills with a one-paragraph pointer left behind).
  A gate test fails when a shipped `AGENTS.md` passes the configured cap. (Built: at 128 KiB the
  67 KB root guide and its longest chain, about 78 KB with `scripts/AGENTS.md`, fit, so nothing was
  trimmed; trimming is for when the test says a guide no longer fits.)

### 2. Generated harness files: `pnpm agents:sync`

`scripts/agents-sync.mjs` (stack-agnostic, beside `owes.mjs`) reads the Claude sources and writes:

- **Skills.** `.claude/skills/*` → `.agents/skills/*`, byte for byte (Codex; OpenCode also reads it).
- **Subagents.** `.claude/agents/*.md` → `.codex/agents/<name>.toml` and `.opencode/agents/<name>.md`.
  The body becomes the instructions. The frontmatter is mapped by rule:
  - no `Edit`/`Write` in `tools` → read-only. OpenCode: an `edit` deny in the agent's `permissions`.
    Codex does not narrow a subagent's sandbox from its agent file, so the path guard refuses an `apply_patch` whose
    payload's `agent_type` is a read-only agent (the sync writes the list where the guard reads it);
  - Playwright tools listed → the agent may use the `playwright` server, and every other agent may not;
  - `model: opus` → no model, so the harness's own default applies (see Decisions).
- **Commands.** `.claude/commands/*.md` → `.opencode/commands/*.md` (same `$ARGUMENTS`, `allowed-tools`
  dropped) and → `.agents/skills/<command>/SKILL.md` for Codex, invoked as `$spec-build specs/x.md`.
  OpenCode reads `.agents/skills` too, so `opencode.json` denies each command's skill id
  (`{ action: "skill", resource: "<command>", effect: "deny" }`), which hides it there and leaves
  the `/command` as the one way in.
  Command bodies are first edited (task 02) so they name no Claude-only tool.
- **MCP.** `.mcp.json` → `[mcp_servers.*]` in `.codex/config.toml` and `mcp.servers` in
  `opencode.json` (`codemode: false`, so the tools are called and seen by name), same wrapper
  scripts. The Redis write tools in `permissions.deny` become Codex `disabled_tools` and OpenCode
  `{ action: "redis_<tool>", resource: "*", effect: "deny" }` rules. One list (`hooks.deniedMcpTools` in
  `agentic.config.json`) feeds all three.
- **Permissions.** `permissions.allow/ask/deny` → OpenCode `permissions` rules (`shell` globs, and
  `read`/`edit` denials for the secret files and build output, as a second layer under the plugin),
  and Codex `.codex/rules/project.rules` (`prefix_rule` allow/prompt/forbidden). Anything that cannot
  be expressed is listed in the script's output and left to the guards. **The allow-list is not the
  safety boundary in any harness; the guards are.**
- Every generated file opens with a "generated by `pnpm agents:sync` — edit `.claude/…`" header,
  and the generated paths go in `hooks.protectedPaths` so a hand edit is refused with that pointer.
  (Built: a mirrored skill is copied byte for byte, so it carries no header; the refusal's pointer
  and `--check` cover it. `.agents/agents-sync.json` lists every file the sync wrote — it removes
  only those and refuses to overwrite any other — plus the read-only subagents, each subagent's
  browser tools, tool by tool as its agent file lists them, and the command-skill ids. Residual:
  under Codex, a read-only subagent runs in the parent's sandbox, and the path guard cannot see a
  write made by a plain shell command (`sed -i`, a redirect); task 07 decides what, if anything,
  closes that.)
- `pnpm agents:sync --check` exits non-zero when any generated file differs from what the sources
  produce. It is a gate step (area `engine`) watching `.claude/`, `.mcp.json`, `AGENTS.md`,
  `agentic.config.json` and the generated paths.

### 3. Guards in every harness

- Split each guard into a **pure decision** (already mostly true: `refusalFor`, the bash rules) and
  an **input adapter**. New `.claude/hooks/lib/harness-input.mjs` normalises a tool call to
  `{ harness, kind: "shell" | "edit" | "read", command?, paths[] }` from:
  - Claude Code: `tool_name` + `tool_input.command` / `file_path`;
  - Codex: `tool_name: "Bash"` + `tool_input.command`, exactly as Claude Code. `tool_name:
    "apply_patch"` carries the whole patch in `tool_input.command`, so the adapter reads its paths
    from the `*** Add File:` / `*** Update File:` / `*** Delete File:` / `*** Move to:` lines
    (relative to `cwd`). MCP tools are `mcp__<server>__<tool>`. A subagent's call adds `agent_type`;
  - OpenCode: what the plugin passes from `execute.before`: `tool` (`shell`, `read`, `edit`,
    `write`, `grep`, `glob`, `skill`, `<server>_<tool>`, all captured; `patch` with `patchText` is
    offered only to some GPT models and was not captured, so its mapping is written from the docs
    and tested from a hand-written fixture), `agent`, and `input` (`command`, `path`, `content`,
    `pattern`, `id`).
- **Codex:** `.codex/hooks.json` runs the same `guard-*.mjs` for `PreToolUse` (shell and
  `apply_patch`), `project-conventions.mjs` for `PostToolUse`, and `session-start.mjs` for
  `SessionStart`. Codex reads files with shell commands, so `guard-bash.mjs`'s `.env` rules cover
  secret reads. The sandbox (`workspace-write`, network off, so a command that needs it, such as a package
  restore, asks to leave the sandbox) is a second layer beside them.
- **OpenCode:** `.opencode/plugins/efn-guards.js`, plain JavaScript in the V2 form with no
  dependencies. Its `ctx.tool.hook("execute.before")` runs the matching guard with the normalised
  JSON on stdin and throws the guard's stderr when it exits 2. `edit`/`write`/`patch` go to the path
  guard, `read`/`grep`/`glob` to the secret-read guard, `shell` to the shell guard, and a denied MCP
  tool is refused outright. Because this hook API is undocumented, the static `permissions` rules
  (§2) deny the secret files and build-output edits as well, so an OpenCode release that drops the
  hook still leaves those refused. The plugin's mapping is tested on its own, so a change to the
  payload shape fails `pnpm test:hooks` instead of letting calls through.
- `hook-tests.mjs` gains, for every rule, the same block/allow pair fed as a Codex payload and as an
  OpenCode plugin call. The plugin's mapping is a small pure module tested with no OpenCode
  install. A harness whose adapter does not exercise a rule fails the gate.

### 4. Session start, GitHub account, status line

- Session context: the Codex `SessionStart` hook runs `session-start.mjs`. The OpenCode plugin runs
  it once per session and pushes its text onto the system prompt in `ctx.session.hook("context")`.
- `GH_TOKEN`: the OpenCode plugin sets it in `ctx.shell.hook("create.before")`. Codex has no such
  hook, so `pnpm agent codex|opencode [args]` (`scripts/agent.mjs`) puts `GH_TOKEN` in the child's
  environment the way `.envrc` does and then starts the harness. The README's "GitHub account"
  section names it.
  Checked live on 2026-12-21 in a throwaway clone whose own git config set
  `agentic.githubAccount`, with the shell's `gh` given an empty `GH_CONFIG_DIR` so that it could
  authenticate through `GH_TOKEN` alone. `pnpm agent codex exec …` and a plain `opencode run` (the
  plugin's hook) both answered `gh api user` with the account. Plain `codex`, and `opencode` with the
  account unset, both answered "gh auth login" (exit 4). No token appeared in either output. The
  plugin resolves the token once per OpenCode process (its `setup`), not per session, so a changed
  account reaches OpenCode when it restarts. It registers the hook last and fails quietly, so an
  OpenCode without `ctx.shell` loses the token and keeps the guards. The machine holds a single gh account, so "while the
  global account differs" was shown by taking the global login away, not by a second account. Under
  a redirected `XDG_CONFIG_HOME` gh finds no login unless `GH_CONFIG_DIR` names its config, and the
  plugin then sets nothing.
- The status line stays Claude-only, and the guide says so.

### 5. Workflow text that names Claude's tools

Commands, agents and skills name `Agent`, `Skill`, `AskUserQuestion`, "the Agent tool",
"`run_in_background`". Each is rewritten in neutral words: "delegate to the `<name>` subagent",
"load the `<name>` skill", "ask the user". Claude-only frontmatter (`allowed-tools`, `tools`,
`model`) stays, because the sync maps it. A gate test greps the shipped instruction files for a
short list of Claude-only tool names outside frontmatter.

### 6. Shipping to generated projects

- `CreateProjectGenerator` copies `AGENTS.md`, `.agents/`, `.codex/`, `.opencode/` and `opencode.json`
  (the explicit root list), with the same exclusions as `.claude` (`new-project`,
  `template-maintenance`, `lessons`, the template's excluded skills) applied to `.agents/skills` and to
  the agent and command mirrors.
- The embedded per-template guides (`new-project-claude.md`, `user-facing-claude.md`) become
  `AGENTS.md` sources (renamed `*-agents.md`). The generator writes `AGENTS.md` from them and a
  short importing `CLAUDE.md`.
- The `Backend.` → namespace and `EasyForNet.slnx` rewrites extend from `.md` under `.claude` to
  `.md` and `.toml` under `.agents`, `.codex` and `.opencode`, and to `AGENTS.md`.
- A tool test generates a project and asserts its mirrors pass `agents:sync --check`, and that no
  excluded skill appears under any harness's directory.
- `security-reviewer`'s department match gains `^\.codex/`, `^\.opencode/`, `^opencode\.json$`,
  `^\.agents/` and `^AGENTS\.md$`. The `template-maintenance` skill gets a section on the mirrors.

## Out of scope — do not touch

- The application templates under `src/*/backend` and `src/*/frontend/web` — nothing changes in
  the apps.
- `scripts/verify.mjs`, `owes.mjs`, `gate.mjs` behaviour beyond the new gate steps: they are
  already plain Node and harness-neutral.
- Other harnesses (Cursor, Gemini CLI, Copilot). The adapter shape should make adding one a
  mapping, not a redesign, but none is built here.
- Moving `.claude/memory/lessons/`: it is plain markdown every harness can read, and `AGENTS.md`
  points at it.

## Done when

- `pnpm verify` passes, including the new `agents:sync --check`, the guide-size test and the
  three-harness hook tests.
- In this repository and in a freshly generated project (`efn cp -n Demo`):
  - **Codex** (`codex` in the repo, project trusted, hooks reviewed in `/hooks`) loads the whole
    guide, lists the project skills, can run `$spec-plan` and delegate to `code-reviewer`. It is
    refused `cat .env`, `git reset --hard`, `git push origin HEAD:main` and an `apply_patch`
    touching `.env`. The `postgres`/`redis`/`playwright` servers start, and `redis` offers no
    writing tool.
  - **OpenCode** shows the same guide, skills, subagents and `/spec`, `/spec-plan`, `/spec-build`,
    and gets the same refusals through its plugin, read and edit tools included.
  - **Claude Code** behaves exactly as it does today (hook tests unchanged, `CLAUDE.md` importing
    `AGENTS.md` resolves).
- `README.md` and the generated README have a short "Using Codex or OpenCode" section: install,
  trust the project, review hooks, `pnpm agent <harness>` for the GitHub account, and what is
  Claude-only.

## Decisions

- **Source of truth:** `.claude/` stays the source people edit; everything for Codex and OpenCode
  is generated from it (plus `.mcp.json` and `agentic.config.json`) by `pnpm agents:sync`.
- **Mirrors are committed**, so a fresh clone works in any harness with no step, and
  `pnpm agents:sync --check` in the gate keeps them in step.
- **Generated projects:** the generator copies the committed mirrors and applies the same C#
  rewrites it applies to `.claude` (extended to `.toml` and to `AGENTS.md`); no Node runs at
  generation time.
- **Models:** Codex and OpenCode subagents use the harness's own default model. No per-harness
  model pinning is added.
- **Duplicate skills in OpenCode:** a skill in both `.claude/skills` and `.agents/skills` appears
  once (the `.agents` copy wins), and the two copies are byte-identical, so nothing is configured.
- **OpenCode line:** V2 (2.x). V1 (`opencode-ai` on npm) reads another config schema and is not
  supported.

## Harness formats (verified)

Captured 2026-12-21 with throwaway repositories, Codex CLI 0.179.0 (model `gpt-6.3-astra`) and
OpenCode 2.6.6 (free model `opencode/deepseek-v4.1-flash-free`). These are the fixtures for the
adapter tests.

### Codex

- A project's `.codex/` layer (config, hooks, rules, agents) loads only when the project is
  **trusted** (`projects."<path>".trust_level = "trusted"` in the user's config, set when the user
  accepts the trust prompt). New or changed hooks are then skipped until reviewed in `/hooks`.
  `codex exec --dangerously-bypass-hook-trust` runs them for one invocation, which is how a
  scripted check runs them.
- Payloads (`transcript_path` dropped):
  ```json
  {"session_id":"…","cwd":"/repo","hook_event_name":"SessionStart","model":"gpt-6.3-astra","permission_mode":"bypassPermissions","source":"startup"}
  {"session_id":"…","turn_id":"…","cwd":"/repo","hook_event_name":"PreToolUse","model":"…","permission_mode":"…","tool_name":"Bash","tool_input":{"command":"cat README.md"},"tool_use_id":"exec-…"}
  {"…":"…","hook_event_name":"PreToolUse","tool_name":"apply_patch","tool_input":{"command":"*** Begin Patch\n*** Add File: notes/a.txt\n+hello\n*** Update File: README.md\n@@\n-probe readme line\n+probe readme line two\n*** End Patch"},"tool_use_id":"exec-…","tool_target_is_remote":false}
  {"…":"…","hook_event_name":"PreToolUse","tool_name":"mcp__echo__echo_read","tool_input":{}}
  {"…":"…","hook_event_name":"PostToolUse","tool_name":"Bash","tool_input":{"command":"…"},"tool_response":"probe readme line\n"}
  ```
  A subagent's calls carry `agent_id` and `agent_type` (`"probe-reviewer"`). Spawning shows up as
  `tool_name` `collaborationspawn_agent` / `collaborationwait_agent`.
- Exit 2 with stderr refused both a shell command and an `apply_patch` (the model saw the stderr).
  The `SessionStart` hook's stdout reached the model.
- `disabled_tools = ["echo_write"]` hid the tool. A `prefix_rule(..., decision = "forbidden")` in
  `.codex/rules/project.rules` refused the command even with approvals bypassed.
- `$probe-skill banana` ran a skill from `.agents/skills`. In this repository, after
  `pnpm agents:sync`, Codex listed every mirrored skill (the commands' `spec-plan` among them) and
  the seven subagents from `.codex/agents/*.toml`, each opening with a `#` comment header. A `.codex/agents/probe-reviewer.toml`
  with only `name`, `description` and `developer_instructions` was spawned with
  `agent_type: "probe-reviewer"`. A first spawn attempt with `task_name: "probe-reviewer"` was
  refused ("agent_name must use only lowercase letters, digits, and underscores"); `probe_reviewer`
  worked.
- `.codex/agents/probe-writer.toml` with `sandbox_mode = "read-only"` was spawned and its
  `touch agent-wrote.txt` succeeded (parent run with its sandbox bypassed, since Codex's sandbox
  cannot start in this environment). With the docs saying the key is not overridable per agent,
  read-only reviewers are enforced by the guard instead.
- In this repository the generated `.codex/config.toml` loaded (the 32 KiB warning on `AGENTS.md`
  went away), `codex mcp list` showed the three servers (it has a per-server `Cwd` column), a
  session called `redis` `dbsize` and `postgres` `list_schemas`, and the `disabled_tools` were
  absent from its tools. In `codex exec` an MCP call waits for an approval it cannot show unless
  approvals are bypassed. `codex execpolicy check --rules .codex/rules/project.rules <command>`
  reports a command's decision: the generated rules allowed `pnpm gate --fast`, prompted for
  `git push`, and forbade the deploy and `rm -rf /`.
- Nested guides: started at the repo root, the prompt held the root `AGENTS.md` and not
  `sub/AGENTS.md`; started in `sub/`, it held both, and still listed the root's `.agents/skills`
  skill.
- A 40 KB `AGENTS.md` was cut at 32 KiB with no warning. `project_doc_max_bytes = 131072` in the
  project's `.codex/config.toml` restored all of it.
- Codex's own sandbox (`workspace-write`) refused every command when Codex itself ran inside
  another sandbox. That is a property of the environment, not of this project.
- A hook command runs in the session's folder (started in `sub/`, `process.cwd()` and the
  payload's `cwd` were both `sub/`), with no project-directory variable set, and Codex expands
  none in it (`${CLAUDE_PROJECT_DIR}`, `${PROJECT_DIR}`, `${PLUGIN_ROOT}` stayed literal). So
  `.codex/hooks.json` finds the guards with `"$(git rev-parse --show-toplevel)"`, which bash and
  PowerShell both expand (not tried on Windows). Matchers are regular expressions (`^Bash$` matched
  the shell tool).
- Codex installs helper binaries on its shell's `PATH` ("PATH aliases"; it skipped them for a
  `CODEX_HOME` under `/tmp`), so `apply_patch` can be run from the shell: `guard-bash.mjs` refuses
  one whose patch is not written in the command.
- Live, in a clone of this repository with the working changes and `.codex/hooks.json`:
  `cat .env`, `git reset --hard`, `git push origin HEAD:main`, `dotnet ef database drop` and an
  `apply_patch` adding `.env.local` were each refused with the guard's message; `cat .env.example`
  ran; `git push -u origin feat/x` passed the guard and was then held by the generated `git push`
  prompt rule (`codex exec` cannot show the approval). The session-start text reached the model.
- A read-only subagent runs in the parent's sandbox, so a write it makes with a plain shell command
  is not refused: command text cannot reliably show every write. Recorded as a limit.
- A shell call with `workdir: /tmp` ran its hook in the session's folder, with the payload's `cwd`
  set to `/tmp`: so the guards are found from the session, and the shell guard reads the branch in
  the payload's `cwd`. A TTY session started with `exec_command` (`bash`) and then typed into with
  `write_stdin` raised a `PreToolUse` hook for the start (seen as `Bash`, command `bash`) and none for
  what was typed: the shell guard refuses a shell, interpreter or database client started with
  nothing to run, or told to read its input (`-i`, `/dev/stdin`, `-`), also through `env`, `exec`,
  `sudo`, `nohup`, `timeout`, `nice`, `stdbuf`, `setsid`, `docker run` and `docker (compose) exec`. A command reached through a variable, or typed into a
  program the rule does not know (`script`, an editor), stays unseen. The inline-patch exception
  takes only a quoted heredoc delimiter (an unquoted one expands `$(…)` in the body) with no line
  equal to it before the last (bash would end the patch there and run what follows).
- Live again with the final `.codex/hooks.json`: `cat .env` and `dotnet ef database drop` refused,
  `cat .env.example` and an `apply_patch` adding `notes/ok.txt` ran, a heredoc `apply_patch` through
  the shell adding `.env.local` refused by the path guard, and `bash` with a TTY refused.
- Each pre-call hook ends `|| exit 2`, so a guard that cannot be found (no git, a folder outside the
  repository) refuses the call. On Windows the `$(…)` form needs PowerShell; not tried there.
- Not checked: whether a command a rule allows runs outside the sandbox (so a `pnpm`/`dotnet`
  restore gets the network) or still asks. Codex's sandbox cannot start in this environment.

### OpenCode 2.6

- Config `opencode.json` (`$schema` `https://opencode.ai/config.json`). A V1-style `permission`
  object or a flat `mcp` map is the V1 schema; V2 uses `permissions` (array) and `mcp.servers`.
- Plugin: a `.js` file in `.opencode/plugins/` exporting `default { id, setup: async (ctx) => {} }`
  loads with no `package.json`. A V1-style `export const X = async () => ({ "tool.execute.before" })`
  plugin is **silently ignored** by V2. Hook points found (none in the published types):
  `ctx.tool.hook("execute.before" | "execute.after", fn)`,
  `ctx.shell.hook("create.before", fn)`, `ctx.session.hook("context", fn, {})`,
  `ctx.permission.hook("evaluate", fn)`.
- `execute.before` event: `{ tool, info, codemode, sessionID, agent, messageID, id, input }`, e.g.
  `{"tool":"shell","agent":"build","input":{"command":"cat README.md"}}`,
  `{"tool":"read","input":{"path":"secret.txt"}}`, `{"tool":"edit","input":{"path":"README.md","oldString":"…","newString":"…"}}`,
  `{"tool":"echo_echo_read","input":{}}`. Throwing an `Error` refused the call, and its message
  reached the model.
- `shell.create.before` event: `{ command, cwd, timeout, shell, env }`. Setting `e.env.X` reached
  the command.
- `session.context` event: `{ sessionID, model, system: [{type:"text",text}], messages, options, agent, tools }`.
  Pushing `{type:"text",text}` onto `system` reached the model.
- The `shell` config key names the executable that runs shell commands, invoked as
  `<shell> -c "<command>"` with a relative path resolved from the project. A wrapper there could
  also host the shell guard; it is not needed while the plugin hook exists.
- `permissions` rules `{ action: "shell", resource: "touch forbidden-probe*", effect: "deny" }` and
  `{ action: "echo_echo_write", resource: "*", effect: "deny" }` refused those calls.
- `.opencode/commands/<name>.md` loads as `/<name>`: `GET /api/command` (`opencode serve`, with
  `location[directory]`) lists it, and `POST /api/session/{id}/command` with `{name, text}` sent the
  template to the model with `$ARGUMENTS` replaced by `text`. `opencode run "/<name> args"` does
  **not** expand a command: the text reaches the model as written (an earlier probe that seemed to
  run one was the model reading the file). The `subagent` tool ran `.opencode/agents/probe-reviewer.md`.
- Path rules: a `read`/`edit` resource is matched against the project-relative path, `*` crosses
  folders (`*.env` refused `notes/.env` and `.env`), `**/x` works, and a later `*.env.example` allow
  let the template through. An `edit` deny refused the `edit` tool and the `write` tool alike
  ("Permission denied: edit"); `patch` was not offered to the model used, so it is untested.
- `opencode mcp list` does not read a project's configuration ("No MCP servers configured" even in
  the probe whose server worked). `GET /api/mcp` on `opencode serve`, with `location[directory]`,
  does: in this repository the generated `opencode.json` brought `postgres`, `redis` and
  `playwright` up as `connected`, a session called `redis_dbsize`, and the denied Redis writing
  tools were absent from its tool list. The schema has `additionalProperties: false`, so the
  generated `opencode.json` carries no header key.
- A YAML comment line inside a command's or an agent's frontmatter (the generated header) is
  accepted. A wildcard action, `{ action: "echo_*", resource: "*", effect: "deny" }` in a subagent's
  `permissions`, hid that server's tools from it (the same subagent without the rule called them).
- OpenCode also lists every skill in the user's own `~/.claude/skills`.
- `execute.before` inputs captured: `{"tool":"glob","input":{"pattern":"**/*.txt"}}`,
  `{"tool":"grep","input":{"pattern":"probe"}}`, `{"tool":"write","input":{"path":"notes/w.txt","content":"w\n"}}`,
  `{"tool":"skill","input":{"id":"dup-skill"}}`. It fired for a shell call that a `permissions`
  rule then denied.
- Rule order: `allow` then `deny` for the same `echo order*` denied it; `deny` then `allow` for
  `echo second*` allowed it, so the last match wins. `{ action: "skill", resource: "only-agents",
  effect: "deny" }` removed that skill from the model's list and refused loading it.
- Plugin context: `ctx.location.directory` is the project's directory, and `import.meta.url` is the
  plugin file's. `execute.after` gets `{ tool, input, status, result: { output, content }, … }`;
  throwing there reached the model as the tool's error (the write had already happened).
- The `shell` tool takes a `workdir` (the folder the command runs in); the plugin's adapter reads
  the branch there. The plugin's session folder is read once, at setup.
- `shell` rules are matched per command: `echo FIRST; git push -u origin feat/y` was asked as
  "echo FIRST, git push -u origin feat/y" and hit the `git push*` ask rule.
- Live, in a clone of this repository with `.opencode/plugins/efn-guards.js`: `cat .env`,
  `git reset --hard`, `git push origin HEAD:main`, `dotnet ef database drop`, a `write` of
  `.env.local`, a `read` of `.env` and a `write` of
  `src/multi-tenant/backend/Source/appsettings.Development.json` were each refused with the guard's
  message; `cat .env.example` and a `write` of `notes/ok.txt` ran; `git push -u origin feat/x` passed
  the plugin and was held by the `git push*` ask rule. The session-start text reached the model.
  With the plugin removed, the `read` of `.env` was still refused ("Permission denied: read").
  A first run with `AGENTS.md` still saying the hooks did not run in OpenCode had the model refuse
  every step itself, without calling a tool.
- A subagent's own `permissions` are appended after `opencode.json`'s: `opencode debug agents` in
  this repository listed `code-reviewer`'s 165 rules with its `edit`/`write`/`patch` `*` denies and
  `playwright_*` deny last, after the project's 16 `playwright_browser_*` allows and its
  `*.env*.example` edit allow, and `qa-engineer`'s per-tool browser allows after its own deny. So a
  rule in `opencode.json` cannot re-allow what an agent file denies.
- Guides: with `sub/AGENTS.md` and `sub2/CLAUDE.md` (no `AGENTS.md` there), reading `sub/x.txt` and
  `sub2/y.txt` brought both guides' instructions in, though neither guide file was read with a tool.
  A root `CLAUDE.md` beside the root `AGENTS.md` was not loaded on its own (seen only after the
  model read it with the read tool).
