# 04: The stack starts its API through the module

**What to build:** `pnpm stack up` starts and waits for its API through the local API module, and otherwise behaves
as it does today. Building into a separate folder when a running API holds the build output moves into the module,
so verify gets it too. Spec: `.scratch/running-local-api/spec.md`, "Finding and starting" and "The stack and
`pnpm dev`".

**Blocked by:** 03 (Verify gets its API from the `local-api` command)

**Status:** ready-for-agent

- [ ] The stack has no API start, wait or record code of its own
- [ ] It still starts its own API on free ports, with the proxy's web origins, and never adopts a developer's
- [ ] Its reuse, age limit, lock, logs and failure file behave as before
- [ ] When a running API holds an app's build output, both the stack and verify build into a separate folder and run from there, on the current source
- [ ] The separate folder is per app, and a process running from it is recognised as ours by every stop
- [ ] Tests cover the choice of build folder and the recognition of processes running from it
- [ ] The scripts guide describes the per-app folder and that verify uses it
- [ ] With `pnpm dev` running, `pnpm stack up` and `pnpm stack down` work for each app and leave the `pnpm dev` API running; Windows is checked, or the ticket says it was not
