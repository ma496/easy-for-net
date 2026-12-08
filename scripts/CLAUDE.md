# scripts — the engine

Plain Node, no model calls except in one place. This is what makes the loop able to *refuse*:
a deterministic program decides whether a change may commit, and the only non-deterministic
step is the one that writes the code.

```
loop.mjs            the whole cycle: look → observe → plan → drain → report
  agent-queue.mjs   the queue: intake, dependency order, one task at a time
    agent-run.mjs   one task: brief → claude -p → verify → review check → commit
      verify.mjs    the gate: static always, live checks when the diff demands them
```

| File | Does |
|------|------|
| `loop.mjs` | One cycle. Brings up what the cycle needs, observes, plans, drains, then says what needs a human. |
| `agent-queue.mjs` | `todo/ → doing/ → done/`. Plans specs into tasks (committed as `Plan <spec>`), enforces `Depends-on:` against the local lanes and the `Task:` lines in history, drains serially, audits its own bookkeeping, and refuses the base branch under `project.workflow: "team"`. |
| `agent-run.mjs` | One task, up to N attempts. The only file that spawns a model (through `lib/claude-session.mjs`). |
| `verify.mjs` | Decides from the diff what must be checked, and fails when a required check could not run. A live check adopts a service already running only when its `/health` names this checkout and `verify.service.freshness` says it serves the current source; a stale one is stopped and replaced on the same port. |
| `test.mjs` | The unit suite, over the roots named in the config. |
| `run-journal.mjs` | Every attempt, its cost, its turns, and why it failed. `pnpm auto:status`. |
| `monitor.mjs` | `pnpm monitor`: a read-only web page on `127.0.0.1:4000` — each spec's tasks by lane with their journal history, and the live stream of an attempt (or a past attempt's saved one), tailed over Server-Sent Events — each subagent the attempt started (one per `Agent` call, its status, usage and final report read from the stream's `task_*` events, running again whenever the lead resumes it with `SendMessage`) with its own filterable log, and the lead beside them with its own tally (tool calls, subagent calls, skills, turns, time, cost), where only a row the line clamp cut off offers "show more". The runner writes its own steps (`Attempt 1 — verifying`, committing, …) into the attempt's stream as `runner_phase` lines, so the feed shows them in order and a task in doing/ shows the step it is on; rows show the time their line carries (none is guessed), and the board shows when a run started and how long finished ones took. Takes no lock and writes nothing, so it runs beside a drain; the pure parts are `lib/monitor.mjs`, the page `lib/monitor-page.html`. |
| `record-build.mjs` | Writes a task's build record into its spec's `docs/builds/<date-time>-<spec>/` (or `adhoc/`). The runner calls it just before committing, so the record is in the task's own commit. |
| `owes.mjs` | What the working tree's change owes — departments in order, and skills — by the same rule the runner enforces. `pnpm owes`; spends nothing. |
| `record-lesson.mjs` | Writes a lesson into `.claude/memory/lessons/`; a lesson names no task. `pnpm lessons` lists them. |
| `claude-contract.mjs` | Probes the installed Claude CLI and checks its stream still carries what the runner reads. `--record` saves fixtures; `--if-changed` is what `loop.mjs` runs. |
| `schedule-drain.mjs` | Installs (or removes) the timer that runs the cycle hands-off. |
| `auto-ship.mjs` | Stages deliberately and commits, with the task trailer that lets the audit pair a commit to its brief. |
| `open-pr.mjs` | Prints (or opens) the pull-request page for the current branch. Never merges. |
| `gate.mjs` | The static gate: solution build, backend and tool tests, web lint + `tsc` + vitest, engine and hook tests, web build. `--changed` runs only the steps whose watched paths changed (`lib/gate-scope.mjs` decides). |
| `serve-api.mjs` | Starts the API on `$PORT` as Development — what verify starts for a live check, a plain `dotnet run` of one fixed build. With `SERVICE_PREBUILT=1` (set by verify when its gate has just run `verify.service.prebuiltBy`) it starts with `--no-build`. `--watch` (what `pnpm dev` passes) runs it under `dotnet watch --non-interactive` instead: an edit hot reload can apply reaches the API at once, a rude edit makes `dotnet watch` rebuild and restart it by itself, and an applied edit that takes effect only at startup (the API's hot-reload handler prints `EFN_HOT_RELOAD_RESTART:`, `lib/watch-output.mjs`) makes this launcher restart `dotnet watch`; no browser opens. Either way it records the API in `.agent-runs/api-<port>.json` — its own pid, the port, and the fingerprint of the backend source it serves (`lib/api-freshness.mjs`), kept current under `--watch` as edits are applied — and removes the record when it exits. |
| `api-fresh.mjs` | `--port <n>`: whether the API recorded on that port serves the backend source as it is now — exit 0 fresh, 1 stale (the source moved on since it started), 5 unknown (no record, or its process is gone); `--stop` stops the recorded process and drops the record. What `verify.service.freshness` names, and what `stack.mjs` asks before reusing its stack. |
| `dev.mjs` | `pnpm dev`: the whole app for a developer — PostgreSQL and Redis through `docker compose` when the probes say they are down, then the API (via `serve-api.mjs --watch`, under `dotnet watch`; `--no-watch` runs it plain), the dev proxy on :3000 and, once the API's `/health` answers, `next dev` on :3001 behind it, each line prefixed. The three ports are `DEV_PROXY_PORT` / `DEV_WEB_PORT` / `DEV_API_PORT` (`lib/dev-ports.mjs`), each checked first: one something else holds — on loopback or the wildcard address, since Windows and macOS let a loopback bind sit beside another app's wildcard listener and hide it — is refused, naming the holder and a free port. The API gets the proxy's port in its `Web` origins. Not part of the loop or the gate. |
| `dev-proxy.mjs` | The development front door on :3000 (loopback only; `--host` opts in to another address), mirroring `docker/Caddyfile`: `/api/*`, `/hubs/*`, `/hangfire*` and `/health` to the API, everything else to `next dev`, WebSocket upgrades piped for the hub and hot reload, `Host` kept, 502 when an upstream is down. Dependency-free; the pure parts are `lib/dev-proxy.mjs`. |
| `stack.mjs` | `pnpm stack up\|status\|down`: the app for a browser check inside a task. It starts the API, `next dev` and the dev proxy detached, each on the first free port from its usual default, so they never collide with a developer's `pnpm dev`. The API's Web origins name the proxy's port. `up` returns once `/health` reports this checkout and the proxy serves a page, records the pids and URLs in `.agent-runs/stack.json` (a live stack of this checkout younger than `AGENT_STACK_MAX_MINUTES` is reused while its API's record says it serves the current source — otherwise it is replaced, on the same ports where they are free), and on failure writes `.agent-runs/stack-failure.json`, which the runner reads to excuse a review read from code. `down` stops every process it started. One `up` runs at a time per checkout (`.agent-runs/stack.lock`). When another API of this checkout holds its `bin/`, the stack's API is built into `.agent-runs/stack-api-bin/` and runs from there, so it serves the task's current code; that API is recorded in `.agent-runs/api-<port>.json` like one `serve-api.mjs` starts. Needs PostgreSQL and Redis already up. The shared pieces with `dev.mjs` are in `lib/dev-stack.mjs`. |
| `stop-api.mjs` | Stops this checkout's running API (anything running from an app's `Source/bin/`), which on Windows locks the build output, and first the `dotnet watch` host of an app's project (`lib/api-process.mjs` `matchWatchHosts`), which would otherwise start that API again. The gate runs it before `dotnet build`; `pnpm stop:api`. |
| `stop-app.mjs` | `pnpm stop` (`--list` to look): stops this checkout's whole running app with one process listing — `pnpm dev` with everything it started (found through the `.agent-runs/dev-run-<pid>.json` record `dev.mjs` keeps, since pnpm starts it by a relative path; a record is acted on only while its pid is still `dev.mjs`), a dev proxy, `serve-api.mjs` or `next dev` started by hand (`lib/dev-stack.mjs` `isAppProcessOf`), the `dotnet watch` host of an app's project and the API running from its `Source/bin/`, and the browser-check stack (`stack.mjs down`) when one is recorded. Containers are left running. |
| `gh-token.mjs` | Prints the token of the chosen account — `git config agentic.githubAccount`, else `project.githubAccount` — from `gh auth token --user` (nothing, exit 0, when none is chosen or it is not signed in here) — what `.envrc` exports as `GH_TOKEN`; the SessionStart hook `.claude/hooks/gh-account.mjs` does the same for Claude Code through `lib/gh-account.mjs`. |
| `pg-ready.mjs` | Whether PostgreSQL accepts connections — the dependency probe for verify and the loop. |
| `redis-ready.mjs` | Whether the Redis in `ConnectionStrings:Redis` accepts a TCP connection — the same probe, for the session store. |
| `mcp/` | The MCP servers `.mcp.json` starts (`postgres`, `redis`, `playwright`), each one pinned. The Playwright wrapper writes to `.playwright-mcp/<branch>/<spec>/<task>/`, from `AGENT_TASK_ID`, which the runner sets (`manual/` outside a run). The PostgreSQL and Redis wrappers read the app's development connection strings and pass them in the server's environment (`lib/mcp-connections.mjs`), so `.mcp.json` names no credential. Stdout is the MCP protocol: a wrapper writes only to stderr. |
| `smoke.mjs` | The live check: health, the OpenAPI document, and an anonymous caller refused. |
| `deploy-vps.mjs` | `pnpm deploy:vps`: puts the app on a Linux server behind Coolify over SSH, from any OS. Uploads `deploy/vps/remote.sh` (POSIX sh, run as root) and runs its `check`/`prepare`/`deploy` phases; the pure parts are `lib/deploy-vps.mjs`. A project whose `docker-compose.coolify.yml` hands the API no `TENANT_URL_TEMPLATE` (the user-facing template's overlay) deploys in single-domain mode (`siteModeOf`, `SITE_MODE=single` to `remote.sh`): the site at the domain, `--www` adding a redirecting `www.`, with no platform subdomain, tenants' router, wildcard DNS or DNS-01. Not part of the loop or the gate, and never run by an agent: `hooks.deniedCommands` refuses it, so only the owner deploys. |
| `lib/` | The pure parts: the department map, spend and budget arithmetic, salvage, memory selection, cross-platform process helpers, the tree-killing deadline runner among them (`proc.mjs`), the timer's files (`schedule.mjs`), remote and PR URLs (`remote.mjs`), the config and its validation (`project-config.mjs`), the queue lock (`queue-lock.mjs`), `Depends-on:` resolution (`task-deps.mjs`), which tasks history says landed (`landed-tasks.mjs`), the planner's folder and team-intake rules (`planning.mjs`), task scopes, stems and lane listing (`task-names.mjs`), what a runner commit may stage (`stage-paths.mjs`), where a build record goes and what it says (`build-record.mjs`), changed-path listing and the tree fingerprint a passing verify is reused on (`changed-paths.mjs`), the services a task needs before it may start (`dependencies.mjs`), a running API's record and source fingerprint (`api-freshness.mjs`), what a line of `dotnet watch` output says happened (`watch-output.mjs`), which gate steps a diff reaches (`gate-scope.mjs`), the gate's step report verify reads (`gate-report.mjs`), the scope a task is verified in and which session verifies the runner answers (`verify-scope.mjs`), journal outcomes (`outcomes.mjs`), how an attempt ended (`attempt-outcome.mjs`), whether a session's stream has finished though its process has not exited (`session-settle.mjs`), and the one streaming `claude -p` session itself — spawn, deadlines, settle, the grace on held pipes (`claude-session.mjs`). |
| `lib/claude-events.mjs` | **The only reader of the Claude CLI's stream-json.** `stream-render.mjs` renders and adds up what it normalises. A CLI release that moves a field is fixed here, and `tests/claude-stream-contract.test.mjs` holds it against captured streams. |

**Two kinds of file live here.** The engine — everything above except `gate`, `serve-api`, `api-fresh`, `dev`, `dev-proxy`, `stack`, `deploy`,
`stop-api`, `stop-app`, `pg-ready`, `redis-ready` and `smoke` — knows nothing about the stack; it asks `lib/project-config.mjs`,
which reads `agentic.config.json`. Those twelve are the stack-specific half: they are what the
config's commands name, and they are where a change to how this repository builds or runs
belongs.

**Every child process goes through `lib/proc.mjs`.** `pnpm` is a `.cmd` shim on Windows, and
`which`, `sleep` and process groups do not exist there; a script that spawns them directly
works on one machine and silently fails on the next.

## Rules

- **No model calls outside `agent-run.mjs`, the planner in `agent-queue.mjs`, and the
  contract probe in `claude-contract.mjs`** — the last on the cheapest model, once per CLI
  version, and never from the gate. Anything else must be able to run on a timer, unattended,
  for free.
- **Every session is started with `resolveModel` / `modelArgs`** from `lib/project-config.mjs`,
  its prompt on stdin, through `lib/proc.mjs`. A session that picks its own model, or takes its
  prompt as an argument, is the one that runs on an unchosen default or fails on Windows'
  command-line limit.
- **Exit codes are the interface.** `0` worked, `1` failed, `3` a spend ceiling stopped it,
  `4` the run never happened (the account cannot run, or a service verification
  needs is down and cannot be started). A caller that cannot tell "out of money" from "never verified"
  will report the wrong thing to a person who is not watching.
- **A required check that could not run is a failure.** Never a pass with a footnote.
- **The scripts never read `.env`.** Ceilings and flags come from the environment the caller
  already has; the timer gets them from the command it was installed with. Two exceptions, both
  through `readDotenvValues` and so reading only the variables they name, nothing else in the file:
  `deploy-vps.mjs` takes `GODADDY_API_KEY` and `GODADDY_API_SECRET` when neither the flag nor the
  environment gives them, and is owner-run only; `dev.mjs` takes `DEV_PROXY_PORT`, `DEV_WEB_PORT` and
  `DEV_API_PORT` (`lib/dev-ports.mjs`) when the environment does not. The engine (`verify.mjs` included) reads none.
- **Pure helpers get unit tests** under the test roots, so `lib/` stays honest. A helper with
  branching logic and no test will be wrong within a month.
