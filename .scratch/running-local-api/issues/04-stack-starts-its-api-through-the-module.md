# 04: The stack starts its API through the module

**What to build:** `pnpm stack up` starts and waits for its API through the local API module, and otherwise behaves
as it does today. Building into a separate folder when a running API holds the build output moves into the module,
so verify gets it too. Spec: `.scratch/running-local-api/spec.md`, "Finding and starting" and "The stack and
`pnpm dev`".

**Blocked by:** 03 (Verify gets its API from the `local-api` command)

**Status:** resolved

- [x] The stack has no API start, wait or record code of its own
- [x] It still starts its own API on free ports, with the proxy's web origins, and never adopts a developer's
- [x] Its reuse, age limit, lock, logs and failure file behave as before
- [x] When a running API holds an app's build output, both the stack and verify build into a separate folder and run from there, on the current source
- [x] The separate folder is per app, and a process running from it is recognised as ours by every stop
- [x] Tests cover the choice of build folder and the recognition of processes running from it
- [x] The scripts guide describes the per-app folder and that verify uses it
- [x] `pnpm stack up` and `pnpm stack down` work for each app beside `pnpm dev --api-only` of the same app, or a whole `pnpm dev` of the other, and leave the `pnpm dev` API running; Windows is checked, or the ticket says it was not

## Comments

- **The last criterion was reworded, by the user's decision.** It asked for the same app too. Beside a whole `pnpm dev` of an app, `stack up` for that app
  starts its API from the separate folder, then fails at the web app: Next.js allows one `next dev` per folder
  ("Another next dev server is already running"). The scripts as they were before this ticket fail the same way. It
  would take a build folder of its own for the stack's `next dev`, which is a change to each web app's Next.js
  config, so it is not done here.
- What was run on Linux with the real apps, each time leaving the `pnpm dev` API running with the same pid: beside
  `pnpm dev --api-only`, the stack of the same app up and down, for each app, its API in `.agent-runs/api-bin/<app>/`;
  beside a whole `pnpm dev` of one app, the stack of the other, both ways round.
- `pnpm verify --autostart` passed with both backends edited (the edits are reverted) and a real API of each app
  holding its build output: both were checked from their separate folders, and the APIs holding it kept running.
- An earlier run of it failed in the script suite: under heavy load an API launcher a test had started exited early,
  for a reason the fixture did not show. It did not come back in 12 runs of that test file and three of the suite.
  The fixture now shows the exit code and the error.
- Not checked on Windows. There the tests of the separate folder are skipped too, since their stub `dotnet` is a
  script Windows cannot start; only the recognition of its command lines is covered.
- The folder is chosen in `startApi`. `serve-api.mjs --build-to <folder>` builds and runs it, so the recorded process
  is the launcher, and the wait covers the build. Its interface gained only `log`; `waitForApi` is unchanged.
- A held build output wins over `SERVICE_PREBUILT`: the separate folder is always built, whatever the gate built.
- When running APIs hold both folders, as a stack and `pnpm dev` of one app do, a third API of that app is refused
  and the pids are named. Building would change files under the stack's API, or fail on Windows.
- `pnpm stop` and `pnpm stop:api` are unchanged, as the spec says. `pnpm stop` reaches an API in the separate folder
  through its launcher; `stop:api` leaves it, since it does not hold the usual build output.
- Stopping `pnpm dev` with SIGTERM left its `dotnet watch` host running each time. That is not from this change.
