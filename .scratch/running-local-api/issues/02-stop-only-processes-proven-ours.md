# 02: Stop only processes proven to be ours

**What to build:** `pnpm stack down` never stops an unrelated program. It stops a recorded process only when that
process is still the one the stack started, names anything it leaves running, and returns once the stopped
processes have gone. This creates the local API module, starting with its stop. Spec:
`.scratch/running-local-api/spec.md`, "Stopping".

**Blocked by:** 01 (Check every app a change touches), for its test setup

**Status:** resolved

- [x] The API, proxy and web processes are each stopped only when alive and recognised as the one recorded
- [x] Recognition covers every way the stack starts a process, including the API run from its separate build folder and the web app started through `pnpm`
- [x] A recorded id that now belongs to something else is left alone and named, and its record is dropped
- [x] A recorded id that is gone has its record dropped, and is not reported as stopped
- [x] When processes cannot be listed, nothing is stopped, the record is kept, and the command exits 1
- [x] The command waits for each process to exit; a survivor is named, its record is kept, and the command exits 1
- [x] A replaced stack comes back on its own ports when nothing else holds them
- [x] The "stopped" line keeps its form, and `pnpm stop` exits 1 when `stack down` does
- [x] Tests run the real `stack down` with an unrelated process recorded as the API, the proxy and the web app in turn, and with real matches
- [x] The scripts guide describes the new rules
- [x] `pnpm stack up` and `pnpm stack down` leave nothing running for each app; Windows is checked, or the ticket says it was not

## Comments

- The module is `scripts/lib/local-api.mjs`. `stopRecorded(recorded, { waitSeconds })` stops any recorded processes
  and returns an `outcome`, `ok` and `message` for each; `recordedApi(repoRoot, { port, pid })` is the local API as it
  takes one, with the pid read from the API's own record when left out. It does not compare the record's app: a caller
  that must stop only one app's API checks that first, as `api-fresh.mjs --stop` does until ticket 03 replaces it.
- A stop waits for everything below the recorded process and in its process group, for 30 seconds
  (`AGENT_STACK_STOP_SECONDS` for the stack). It is never forced: a survivor is reported.
- After a partly failed stop, the record keeps only the processes left. `stack up` then refuses to start rather than
  overwrite it, and never reuses a record that lacks one of the three.
- Every replaced stack asks for its own ports, not only one replaced for its old source.
- A process is recognised by its command line. Reuse in `stack up` still asks only whether the recorded proxy and web
  ids are alive.
- `next dev` starts a detached helper of its own as it exits, which ends by itself within about two seconds.
- Checked on Linux with the real apps: each one up and down, the API run from the separate build folder beside another
  running API, and a real `pnpm dev`. Not checked on Windows; its command lines are covered by unit tests only.
- Changed after the code review: what ignores being told to stop is forced after 5 seconds, while it is still provably
  the process listed before the stop (`dotnet watch` ignores SIGTERM on Linux). `stack up` now reuses a stack only
  when its proxy and web ids are recognised as `stack down` recognises them. On Windows nothing is forced: a stop ends
  a process outright there.
