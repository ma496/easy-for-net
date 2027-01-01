# 01: Check every app a change touches

**What to build:** `pnpm verify --autostart` checks the local API of each app the change touches, and reports one
result per app. A user-facing backend change is checked against the user-facing API, and a change to both backends
checks both, one after the other. This is the spec's "First ticket", made in the existing scripts ahead of the
module. Spec: `.scratch/running-local-api/spec.md`.

**Blocked by:** None (can start immediately)

**Status:** ready-for-agent

- [ ] Changed paths are mapped to apps through the configured `apps` list, and each service check runs once per touched app, in the config's order
- [ ] Each app's start, dependency probes, freshness check and stop run for that app
- [ ] A running API whose record names another app is neither adopted nor stopped; verify starts its own on another port
- [ ] A running API of the wanted app on current source is still adopted, and a stale one is still replaced on the same port
- [ ] With `--api`, an app that server does not serve fails
- [ ] An API verify started is stopped before the next app is checked, unless `--keep-stack` is given
- [ ] If one app's check fails, the other is still checked, and the run fails
- [ ] A changed file outside every app counts for every app; a check that needs no service runs once
- [ ] Results name the app (`smoke (user-facing)`) only when the checkout has more than one
- [ ] Tests run the real verify command in a temporary git checkout with its own config and a stub API launcher, and cover both halves of fault 1: starting the wrong app, and adopting it
- [ ] The test setup is reusable by the later tickets, uses free ports, cleans up its processes, and assumes no template path
- [ ] The scripts guide and both templates' development documents describe the new behaviour
- [ ] `pnpm verify --autostart` passes with a user-facing backend change, a multi-tenant one, and both, each against the real API
