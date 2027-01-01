# 03: Verify gets its API from the `local-api` command

**What to build:** `local-api up` adopts or starts the local API of a named app and says where it is;
`local-api down` stops it. Verify uses the two as configured commands and keeps no start, wait or stop logic of its
own, so it stays generic. A dead API process ends the run at once, a dependency is judged by its probe's exit code,
and `--api` is judged by its own port's record. Spec: `.scratch/running-local-api/spec.md`, "The module and its
command", "Finding and starting", "Waiting" and "Verify".

**Blocked by:** 01 (Check every app a change touches), 02 (Stop only processes proven to be ours)

**Status:** resolved

- [x] `up` takes an app and a port, writes progress to stderr and one JSON line (`url`, `port`, `started`) to stdout, and exits 0 only when the API is usable, else 1 with the reason
- [x] `up` adopts only an API proven to be this checkout, this app, alive and on current source
- [x] `up` replaces a stale API of the wanted app on its port, leaves anything else alone, and tries up to three ports
- [x] `up` has an adopt-only option and a pinned-URL option that implies it and takes the port from the URL
- [x] When `up` fails, nothing it started is left running
- [x] `down` follows the stop rules of ticket 02 and stops only the named app's API
- [x] The wait ends when the wanted API answers, another answers, the process dies, or 300 seconds pass, and says which; a dead process shows the end of its log
- [x] The launcher is started directly, not through a shell, and is still told when the gate has just built the solution
- [x] Dependencies use the shared exit-code rule and the chosen app's settings
- [x] Verify's service config is the `up` and `down` commands, `port`, `prebuiltBy` and the dependencies, and verify knows nothing about .NET
- [x] `--autostart`, `--api` and `--keep-stack` keep their meaning, and `--keep-stack` prints the `down` command
- [x] The old freshness command and verify's separate service record are gone, and nothing refers to them
- [x] Ticket 01's regression tests still pass
- [x] Tests run the real commands for: an API that is stale, unrecorded, or another checkout's; a process that dies; a port lost to another process; a probe that fails while printing and one that passes silently; `--api` on another port; no `--autostart`; a second `up` after `down`; a single-app checkout
- [x] The scripts guide, both templates' development documents and the probes' comments match the new behaviour
- [x] `pnpm verify --autostart` passes for each app against the real API

## Comments

- The module is `scripts/lib/local-api.mjs`. `up` is `findOrStartApi`, made of two halves for the other callers:
  - `startApi(repoRoot, { app, port, env, logPath })` starts the launcher detached, resolves to `{ pid, logPath }`, and
    rejects when it cannot start. Ticket 04 puts the separate build folder behind it; the stack passes its web
    origins as `env` and its own log as `logPath`.
  - `waitForApi(repoRoot, { app, port, pid, waitSeconds })` resolves to `{ outcome, ok, reason }`, the outcome `up`,
    `other`, `exited` or `timeout`. It starts and stops nothing, so ticket 05 passes 600 seconds and decides itself.
    `app` is the `apps` entry in both.
- `down` is `stopApi(repoRoot, { app, port, waitSeconds })`. It exits 1 for a live API of another app, which it leaves.
- Dependencies are probed before a stale API is stopped, so one that is down costs nobody a running API.
- A port whose recorded API is alive but not answering yet, as while it builds, is passed over. Starting there
  would overwrite the only record of that API.
- An API verify started that does not stop is its own failed result, `stop the service (<app>)`.
- `LOCAL_API_WAIT_SECONDS` and `LOCAL_API_STOP_SECONDS` shorten the waits, for the tests.
- `stack up` now probes its dependencies with the settings of the app it starts; it used the first app's.
- Not checked on Windows.
