# 05: `pnpm dev` refuses another API on its port

**What to build:** `pnpm dev` waits for its API with the module's shared wait. If another API answers on its port, it
stops and says so, rather than starting the web app against the wrong one. A slow first build is still tolerated.
Spec: `.scratch/running-local-api/spec.md`, "Waiting" and "The stack and `pnpm dev`".

**Blocked by:** 03 (Verify gets its API from the `local-api` command)

**Status:** ready-for-agent

- [ ] `pnpm dev` has no wait loop of its own
- [ ] When another checkout's or another app's API answers on its port, it stops everything it started, says what answered, and exits 1
- [ ] When its API process exits, it still stops the rest, as now
- [ ] After 600 seconds without an answer, it still starts the web app with a warning
- [ ] Its services, port refusal, `dotnet watch`, `--api-only`, `--web-only` and shutdown are unchanged
- [ ] Tests cover the wait's outcomes as `pnpm dev` uses them, with a short timeout
- [ ] The scripts guide describes the refusal
- [ ] `pnpm dev` starts each app, and Ctrl+C leaves nothing running
