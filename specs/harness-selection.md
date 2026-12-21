Let a generated project choose its coding-agent harnesses: Claude Code by default, Codex and OpenCode on request
Status: building

Today `efn cp` ships every harness: `.claude/` plus the Codex and OpenCode copies (`.agents/`,
`.codex/`, `.opencode/`, `opencode.json`), and `pnpm agents:sync` always writes both copies, turning
each command into a skill under `.agents/skills/` even though only Codex needs that. A project
whose team uses Claude Code alone carries three folders of files it never reads. This spec makes
the harnesses a choice: `--harness` at generation (default `claude`), recorded as
`harnesses.enabled` in `agentic.config.json`, honoured by the sync, and changeable later with
`pnpm agents:enable` / `pnpm agents:disable`. Claude Code is always on, since `.claude/` is the
source every other harness is copied from. It builds on `specs/multi-harness.md` (done).

## Scope

### Configuration
- `agentic.config.json` gains `harnesses.enabled`: the extra harnesses, a subset of
  `["codex", "opencode"]` (Claude is implied and is not listed). `harnesses.codex.projectDocMaxBytes`
  stays where it is. This repository enables both, so its own copies are unchanged.
- `scripts/lib/project-config.mjs` validates it: an array, only `codex` and `opencode`, no
  duplicates. A missing key means `[]` (Claude only).

### The sync (`scripts/agents-sync.mjs`, `scripts/lib/agents-sync.mjs`, `scripts/lib/harness-config.mjs`)
- `plan()` takes the enabled set and writes only what it covers:
  - **codex**: `.agents/skills/<skill>/**`, the command skills `.agents/skills/<command>/SKILL.md`,
    `.codex/agents/*.toml`, `.codex/config.toml`, `.codex/rules/project.rules`, `.codex/hooks.json`.
  - **opencode**: `.opencode/agents/*.md`, `.opencode/commands/*.md`, `opencode.json`,
    `.opencode/plugins/efn-guards.js`.
  - **always**: the `permissions.deny` MCP entries in `.claude/settings.json`, and the manifest.
- **Commands become skills only for Codex.** With Codex off there is no `.agents/` folder at all.
  OpenCode reads `.claude/skills/` itself, so it needs no copy. `opencode.json` keeps its deny
  rules for the command-skill ids whether or not Codex is on, so OpenCode's output never depends
  on Codex (a rule for a skill that does not exist is harmless).
- **The manifest moves to `.agents-sync.json` at the repository root** and is always written,
  whatever the enabled set: its `files` (what the sync owns), its `agents` lists (read-only
  subagents, browser tools) and `commandSkills`. Every reader moves with it:
  `.claude/hooks/lib/agent-access.mjs`, `hook-tests.mjs`, the generator, `AgentLayerTests`, and the
  `hooks.protectedPaths` pattern in `agentic.config.json` (which stops naming
  `.agents/agents-sync.json`). On its first run after the move, the sync reads an old
  `.agents/agents-sync.json` as the previous manifest when the root one is absent, then deletes it.
- **The sync takes over the two hand-written harness files.** Their sources move to
  `scripts/agents/harness-files/codex/hooks.json` and
  `scripts/agents/harness-files/opencode/plugins/efn-guards.js`. The sync copies them byte for byte to
  `.codex/hooks.json` and `.opencode/plugins/efn-guards.js` (unchanged paths, so the plugin's
  relative imports still resolve). They join `hooks.protectedPaths` and the manifest, so enabling a
  harness creates them and disabling it removes them.
- Disabling a harness removes every file the manifest says the sync wrote for it, and the
  directories left empty, and nothing else. A hand-made file under `.codex/` or `.opencode/` stays.
- Template overlays (`src/<template>/overlay/`) get mirrors for the enabled set only, as the root does.

### `pnpm agents:enable` / `pnpm agents:disable`
- `pnpm agents:enable <codex|opencode> [...]` and `pnpm agents:disable <codex|opencode> [...]`
  (`scripts/agents-enable.mjs`, logic in `scripts/lib/`) add or remove names in
  `harnesses.enabled`, then run the sync, and print what was written or removed and what to commit.
- They change only that array's text in `agentic.config.json` and leave the rest of the file byte
  for byte (adding the `enabled` key when it is missing).
- `claude` is refused with "Claude Code is always on". An unknown name is refused, listing the
  valid ones. Enabling one already on, or disabling one already off, changes nothing and says so.

### The CLI (`tool/EasyForNetTool`)
- `efn cp` gets `--harness` / `-H` (`-h` is already help in `Program.cs`). The value is
  comma-separated `claude`, `codex`, `opencode`, or `all`; the default is `claude`. `claude` is
  added when left out. An unknown name is a `UserFriendlyException` naming the valid values
  (`ArgumentInfo.cs`, `Parsing/CreateProjectArgument.cs`).
- `CopyAgentLayer` always copies `.claude`; copies `.agents` and `.codex` only with Codex, and
  `.opencode` and `opencode.json` only with OpenCode. It always copies `.agents-sync.json`.
- `ApplyOverlay` skips an overlay's `.agents`, `.codex` and `.opencode` folders for a harness that
  is off.
- `PruneSyncManifestAsync` reads the root `.agents-sync.json` and also drops the entries that
  belong to a harness that is off.
- A new `WriteHarnessesAsync` writes `harnesses.enabled` into the project's `agentic.config.json`,
  as `WriteAppsAsync` writes `apps`.
- No Node runs at generation, as now: the project's `pnpm agents:sync --check` passes as generated,
  for every choice.

### Generated documents
- The Codex and OpenCode passages in `new-project-agents.md`, `user-facing-agents.md`,
  `new-project-readme.md` and `user-facing-readme.md` are wrapped in
  `efn:harness:codex:start/end` and `efn:harness:opencode:start/end` markers (passages naming both
  sit inside an `efn:harness:any:start/end` pair kept when either is on). The generator removes the
  marked blocks of harnesses that are off and strips the markers that remain, as it does for
  `efn:examples`.
- Both READMEs gain a short "Add Codex or OpenCode later" section, outside every marker:
  `pnpm agents:enable codex`, then commit what it wrote.

### Tooling that assumes both harnesses
- `pnpm agent codex|opencode` (`scripts/lib/agent-launch.mjs`) refuses a harness that is not
  enabled, saying `pnpm agents:enable <name>` turns it on.
- `.claude/hooks/hook-tests.mjs` keeps sending every case through the Codex and OpenCode payload
  shapes (that tests the guards, not the files). It runs the real `.codex/hooks.json` and loads
  the OpenCode plugin only when that harness is enabled, and says which it skipped.
- `scripts/gate.mjs`: the `agents:sync --check` step also watches `scripts/agents/harness-files/`,
  `.agents-sync.json` and the new enable script; the hook-tests step watches the harness-file
  sources in place of `.codex/hooks.json` and `.opencode/plugins/`.

### Documentation in this repository
- Root `AGENTS.md` (the "One source, three harnesses" note and the generator paragraph, including
  the root-file list now holding `.agents-sync.json`), `.claude/AGENTS.md` (the Codex and OpenCode
  paragraphs: the sync now writes `hooks.json` and the plugin, from their sources), and the
  `new-project` and `template-maintenance` skills (the `--harness` option, `agents:enable`). Then
  `pnpm agents:sync`.

## Out of scope — do not touch

- The guards themselves (`guard-*.mjs`, `harness-input.mjs`, `opencode-route.mjs`): what they refuse
  does not change.
- What each harness's copy says: the agent, command and config translations stay as they are; only
  whether they are written changes.
- Claude Code's own layer: `.claude/` is copied whole as today, and `CLAUDE.md`/`project-claude.md`
  are untouched.
- Adding any harness beyond Codex and OpenCode.
- `publish-package.sh` and the version/tag coupling.

## Done when

- `pnpm verify` passes in this repository, with both harnesses enabled and every copy unchanged
  except the manifest's move to `.agents-sync.json` and the two harness files now listed in it.
- `scripts/tests/agents-sync.test.mjs` covers each enabled set (`[]`, `[codex]`, `[opencode]`,
  both): with `[]` nothing is planned under `.agents/`, `.codex/` or `.opencode/`; command skills
  appear only with `codex`; `opencode.json` is identical with and without `codex`; disabling a
  harness removes its files (`hooks.json` and the plugin included) and leaves a non-owned file in
  the same folder; an old `.agents/agents-sync.json` is read once and removed.
- `scripts/tests/project-config.test.mjs` accepts the valid `harnesses.enabled` values and refuses
  `claude`, an unknown name, a duplicate and a non-array.
- A test for the enable/disable logic: the array's text is edited and nothing else in the file
  moves; a missing `enabled` key is added; `claude` and unknown names are refused; a no-op says so.
- `scripts/tests/agent-launch.test.mjs`: a disabled harness is refused with the enable hint.
- Tool tests: the parser reads `--harness` / `-H` and `all`, adds `claude`, refuses an unknown
  name; `AgentLayerTests` lays out each template for `claude`, `claude,codex`, `claude,opencode`
  and `all` and runs `agents:sync --check` in each; the harness markers are balanced in all four
  embedded documents and none survives in a generated one.
- By hand: `efn cp -n Demo` (from a local build) gives a project with `.claude/` and
  `.agents-sync.json` but no `.agents/`, `.codex/`, `.opencode/` or `opencode.json`, whose
  `AGENTS.md` and `README.md` do not mention Codex or OpenCode outside the "add later" section;
  `pnpm agents:enable codex` in it writes `.agents/skills/` (commands included) and `.codex/`
  (with `hooks.json`), and `pnpm agents:sync --check` then passes; `pnpm agents:disable codex`
  returns the tree to how it was generated.
