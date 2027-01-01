# 02: Stop only processes proven to be ours

**What to build:** `pnpm stack down` never stops an unrelated program. It stops a recorded process only when that
process is still the one the stack started, names anything it leaves running, and returns once the stopped
processes have gone. This creates the local API module, starting with its stop. Spec:
`.scratch/running-local-api/spec.md`, "Stopping".

**Blocked by:** 01 (Check every app a change touches), for its test setup

**Status:** ready-for-agent

- [ ] The API, proxy and web processes are each stopped only when alive and recognised as the one recorded
- [ ] Recognition covers every way the stack starts a process, including the API run from its separate build folder and the web app started through `pnpm`
- [ ] A recorded id that now belongs to something else is left alone and named, and its record is dropped
- [ ] A recorded id that is gone has its record dropped, and is not reported as stopped
- [ ] When processes cannot be listed, nothing is stopped, the record is kept, and the command exits 1
- [ ] The command waits for each process to exit; a survivor is named, its record is kept, and the command exits 1
- [ ] A replaced stack comes back on its own ports when nothing else holds them
- [ ] The "stopped" line keeps its form, and `pnpm stop` exits 1 when `stack down` does
- [ ] Tests run the real `stack down` with an unrelated process recorded as the API, the proxy and the web app in turn, and with real matches
- [ ] The scripts guide describes the new rules
- [ ] `pnpm stack up` and `pnpm stack down` leave nothing running for each app; Windows is checked, or the ticket says it was not
