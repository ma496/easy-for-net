---
scope: scripts/tests, src/*/backend/Tests, src/*/frontend/web tests
learned: 2026-12-23
---

# Write tests that hold in a default generated project

The backend, web and engine tests ship to generated projects, whose CI runs them. The default project
differs from this repository: Codex and OpenCode are off (no `.agents`, `.codex`, `.opencode`,
`opencode.json`), only `en.json` is shipped, there is one app at `src/backend` and `src/frontend/web`,
and `agentic.config.json` is reformatted. A test that assumes otherwise passes here and is red there.
Take a layer copy from `scripts/tests/layer-copy.mjs`, ask `ILocalizationResourceStore` whether a
culture is shipped, and never name `src/multi-tenant` as a path that exists.
