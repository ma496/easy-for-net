@AGENTS.md

# Claude Code

`AGENTS.md`, imported above, is the guide every agent harness reads. This part covers only what
Claude Code alone has.

- **Settings.** `.claude/settings.json` (shared, checked in) holds the permissions, the hooks and
  the status line; personal overrides go in the git-ignored `.claude/settings.local.json`, never in
  `settings.json`. `enabledMcpjsonServers` there turns on the three `.mcp.json` servers.
- **Hooks.** `settings.json` runs the guards in `.claude/hooks/` on every matching tool call, in
  every permission mode: `guard-bash.mjs` for the Bash and PowerShell tools,
  `guard-protected-paths.mjs` for Edit/Write/NotebookEdit, `guard-secret-reads.mjs` for Read and
  Grep, `project-conventions.mjs` after an edit, and `session-start.mjs` with `gh-account.mjs` when a
  session starts. `.claude/AGENTS.md` describes each one.
- **GitHub account.** The SessionStart hook `.claude/hooks/gh-account.mjs` writes the chosen
  account's token to `$CLAUDE_ENV_FILE`, which Claude Code applies to every shell command of the
  session; when that account is not signed in to `gh` on the machine, the session start says so.
- **Status line.** `.claude/statusline.mjs` shows the branch, the tree state and the open specs.
- **Agents' model.** Every agent in `.claude/agents/` runs on `opus` through its `model:` line.
