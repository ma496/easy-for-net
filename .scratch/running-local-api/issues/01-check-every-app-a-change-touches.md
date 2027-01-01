# 01: Check every app a change touches

**What to build:** `pnpm verify --autostart` checks the local API of each app the change touches, and reports one
result per app. A user-facing backend change is checked against the user-facing API, and a change to both backends
checks both, one after the other. This is the spec's "First ticket", made in the existing scripts ahead of the
module. Spec: `.scratch/running-local-api/spec.md`.

**Blocked by:** None (can start immediately)

**Status:** resolved

- [x] Changed paths are mapped to apps through the configured `apps` list, and each service check runs once per touched app, in the config's order
- [x] Each app's start, dependency probes, freshness check and stop run for that app
- [x] A running API whose record names another app is neither adopted nor stopped; verify starts its own on another port
- [x] A running API of the wanted app on current source is still adopted, and a stale one is still replaced on the same port
- [x] With `--api`, an app that server does not serve fails
- [x] An API verify started is stopped before the next app is checked, unless `--keep-stack` is given
- [x] If one app's check fails, the other is still checked, and the run fails
- [x] A changed file outside every app counts for every app; a check that needs no service runs once
- [x] Results name the app (`smoke (user-facing)`) only when the checkout has more than one
- [x] Tests run the real verify command in a temporary git checkout with its own config and a stub API launcher, and cover both halves of fault 1: starting the wrong app, and adopting it
- [x] The test setup is reusable by the later tickets, uses free ports, cleans up its processes, and assumes no template path
- [x] The scripts guide and both templates' development documents describe the new behaviour
- [x] `pnpm verify --autostart` passes with a user-facing backend change, a multi-tenant one, and both, each against the real API

## Comments

- `--api` now takes the port its record is looked up by from the URL, and starts nothing. Without it, an app the
  named server does not serve could pass on the default port's record. This is fault 5, due in ticket 03.
- A moved file counts at both its paths, so a move between apps checks both.
- A service that could not be used is reported as each app's own check, as in `smoke (user-facing)`, where it was
  one `live checks` result.
- The test setup is `scripts/tests/script-checkout.mjs`. It takes the service commands from the committed config,
  so a ticket that changes them is tested with its own.
- Not checked on Windows.
