# 05: `pnpm dev` refuses another API on its port

**What to build:** `pnpm dev` waits for its API with the module's shared wait. If another API answers on its port, it
stops and says so, rather than starting the web app against the wrong one. A slow first build is still tolerated.
Spec: `.scratch/running-local-api/spec.md`, "Waiting" and "The stack and `pnpm dev`".

**Blocked by:** 03 (Verify gets its API from the `local-api` command)

**Status:** resolved

- [x] `pnpm dev` has no wait loop of its own
- [x] When another checkout's or another app's API answers on its port, it stops everything it started, says what answered, and exits 1
- [x] When its API process exits, it still stops the rest, as now
- [x] After 600 seconds without an answer, it still starts the web app with a warning
- [x] Its services, port refusal, `dotnet watch`, `--api-only`, `--web-only` and shutdown are unchanged
- [x] Tests cover the wait's outcomes as `pnpm dev` uses them, with a short timeout
- [x] The scripts guide describes the refusal
- [x] `pnpm dev` starts each app, and Ctrl+C leaves nothing running

## Comments

- **Ctrl+C left one process; ticket 06 fixed it.** As this ticket left it: Both apps start, and Ctrl+C stops the API, the proxy and the web app, but
  `dotnet-watch.dll` (SDK 11.0.101, Linux) stays, idle and holding no port. It ignores SIGTERM, which is what
  `killTree` sends, whoever sends it; only SIGKILL ended it. It was there before this ticket: the `dev.mjs` of
  b5dcee62 left it in 3 runs of 3. `--no-watch` leaves nothing. Shutdown is out of the spec's scope and this ticket
  keeps it unchanged, so it is not fixed here. A fix would end what is still alive a few seconds after SIGTERM.
- The same fault reaches `serve-api.mjs` when it restarts `dotnet watch` after a startup-only edit: the old host stayed
  alive, and no second "Application started" was seen within 45 seconds while `/health` kept answering, so the old
  API was probably still serving. Not looked into further.
- The wait watches the launcher, which lives on under `dotnet watch`. Checked with the real user-facing app: a build
  that failed was waited out and the web app started once it was fixed. The launcher restarting `dotnet watch` was
  seen only after the wait had ended; `pnpm dev` ran on.
- Checked with the real multi-tenant app: another checkout's answer on its port while it built ended the command with
  exit 1, what answered was named, and nothing was left.
- `--api-only` has no wait, as before, so it does not notice another API that takes the port while it builds.
- `LOCAL_API_WAIT_SECONDS` shortens the wait here too, for the tests.
- Not checked on Windows.
