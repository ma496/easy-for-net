# 06: Every stop ends `dotnet watch`

**What to build:** `pnpm dev`'s shutdown, the API restarts of `serve-api.mjs --watch`, `pnpm stop` and
`pnpm stop:api` end `dotnet watch`, which ignores SIGTERM on Linux. They use the rule the local API module already
has: tell it to stop, then force what is still there after 5 seconds while it is provably the same process. Decided
by the user after the review. It changes what the spec's "Out of Scope" says of `pnpm dev`'s shutdown; how
`pnpm stop` and `pnpm stop:api` find processes stays as it is. Spec: `.scratch/running-local-api/spec.md`.

**Blocked by:** 05 (`pnpm dev` refuses another API on its port)

**Status:** resolved

- [x] The rule has one implementation, in the local API module
- [x] Ctrl+C on `pnpm dev` leaves nothing running, and no record of its API
- [x] An edit that needs a restart ends the old `dotnet watch` and its API before the new one starts, and the new code is served
- [x] `pnpm stop` and `pnpm stop:api` end `dotnet watch` and exit 0
- [x] What still survives is named, with exit code 1
- [x] Tests cover each with a `dotnet watch` that ignores SIGTERM
- [x] The scripts guide describes it
- [x] Checked with the real apps on Linux; Windows is checked, or the ticket says it was not

## Comments

- The rule is `stopTrees` in `scripts/lib/local-api.mjs`; `stopRecorded` uses it too. It also tells the processes
  below one that leads no process group: on a restart only `dotnet watch` was told, which does not pass it on, so
  the old API kept the port and kept serving the old code. The test of the restart failed that way before the fix.
- Checked with both real apps on Linux. After an edit to a feature's `AddServices` the old host and API had gone and
  the new code ran, 31 and 22 seconds after the edit, build included. Ctrl+C, `stop-api` and `stop-app` each left no
  process and no record, in 5.4 to 6 seconds: `dotnet watch` always uses up its 5 seconds.
- On Linux, `stop-api` now ends a running `pnpm dev`, since its API's launcher ends with `dotnet watch`. So do the
  gate's backend build and a second `pnpm dev`, which run it. Before, `pnpm dev` stayed up without its API. On
  Windows the host was ended already.
- Found in review and fixed: `pnpm stop` forced `pnpm dev` while it was stopping by itself, and `pnpm dev` left
  `dotnet watch` behind when the launcher above it was killed outright.
- No test covers a survivor of these commands, since nothing survives being forced in a test. `stack down` and
  `local-api down` have theirs, for a process that can no longer be proven ours.
- Not checked on Windows. There, being told to stop already ends a process, and the new tests are skipped.
