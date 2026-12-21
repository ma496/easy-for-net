---
scope: scripts/lib/project-config.mjs, agentic.config.json, .claude/hooks
learned: 2026-12-21
---

# Read every config value defensively where project-config.mjs exports it

Every guard in `.claude/hooks/` imports `scripts/lib/project-config.mjs`, and an uncaught error
makes a hook exit 1, which the harness reads as "the hook broke, carry on": the call goes through
unguarded. `merge()` copies a non-object override as it is, so a key hand-edited to `null` in
`agentic.config.json` reaches the module's top-level exports, and `validateConfig` does not run on
import (on purpose). An export such as `config.harnesses.codex.projectDocMaxBytes` therefore needs
optional chaining and a fallback to `DEFAULTS`, with a test that spawns a real guard on a broken
config copy and expects exit 2 (see `project-config.test.mjs`). The exports read from
`config.project.*` still read it directly: `"project": null` crashes every hook today.
