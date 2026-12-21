# scripts — the tooling

Plain Node, no model calls. A deterministic program decides whether a change may be committed
(`verify.mjs`), what a diff owes (`owes.mjs`), and how the app runs; the interactive session
(`/spec-build`, `/feature`, `/ship`) is what writes the code and calls them.

```
verify.mjs      the gate: static always (gate.mjs), live checks when the diff demands them
owes.mjs        which agents and skills the working tree's diff owes
dev.mjs         the whole app for a developer
stack.mjs       the app for a browser check, on free ports
```

| File | Does |
|------|------|
| `verify.mjs` | Decides from the diff what must be checked, and fails when a required check could not run. A live check adopts a service already running only when its `/health` names this checkout and `verify.service.freshness` says it serves the current source; a stale one is stopped and replaced on the same port. |
| `test.mjs` | The unit suite, over the roots named in the config. |
| `owes.mjs` | What the working tree's change owes — departments in order, and skills — from the `departments` and `skills` maps in `agentic.config.json`. `pnpm owes`; spends nothing. |
| `agents-sync.mjs` | `pnpm agents:sync`: writes the Codex and OpenCode copies of `.claude/` (skills, agents, commands), their configuration (`.codex/config.toml`, `.codex/rules/project.rules` and `opencode.json`: MCP servers from `.mcp.json`, permissions from `.claude/settings.json`, `hooks.deniedMcpTools`; `lib/harness-config.mjs`), the denied MCP entries of `.claude/settings.json`'s `permissions.deny`, and the manifest `.agents/agents-sync.json`, which lists what it wrote (it removes only its own files and refuses to overwrite another's), the read-only and browser subagents the path guard enforces, and the command skills OpenCode hides. `--check` writes nothing and fails when a copy differs; the gate runs it. The mapping is `lib/agents-sync.mjs`. |
| `open-pr.mjs` | Prints (or opens) the pull-request page for the current branch. Never merges. |
| `gate.mjs` | The static gate: solution build, backend and tool tests, web lint + `tsc` + vitest, engine and hook tests, web build. `--changed` runs only the steps whose watched paths changed (`lib/gate-scope.mjs` decides). |
| `serve-api.mjs` | Starts the API on `$PORT` as Development — what verify starts for a live check, a plain `dotnet run` of one fixed build. With `SERVICE_PREBUILT=1` (set by verify when its gate has just run `verify.service.prebuiltBy`) it starts with `--no-build`. `--watch` (what `pnpm dev` passes) runs it under `dotnet watch --non-interactive` instead: an edit hot reload can apply reaches the API at once, a rude edit makes `dotnet watch` rebuild and restart it by itself, and an applied edit that takes effect only at startup (the API's hot-reload handler prints `EFN_HOT_RELOAD_RESTART:`, `lib/watch-output.mjs`) makes this launcher restart `dotnet watch`; no browser opens. Either way it records the API in `.agent-runs/api-<port>.json` — its own pid, the port, and the fingerprint of the backend source it serves (`lib/api-freshness.mjs`), kept current under `--watch` as edits are applied — and removes the record when it exits. |
| `api-fresh.mjs` | `--port <n>`: whether the API recorded on that port serves the backend source as it is now — exit 0 fresh, 1 stale (the source moved on since it started), 5 unknown (no record, or its process is gone); `--stop` stops the recorded process and drops the record. What `verify.service.freshness` names, and what `stack.mjs` asks before reusing its stack. |
| `dev.mjs` | `pnpm dev`: the whole app for a developer — PostgreSQL and Redis through `docker compose` when the probes say they are down, then the API (via `serve-api.mjs --watch`, under `dotnet watch`; `--no-watch` runs it plain), the dev proxy on :3000 and, once the API's `/health` answers, `next dev` on :3001 behind it, each line prefixed. The three ports are `DEV_PROXY_PORT` / `DEV_WEB_PORT` / `DEV_API_PORT` (`lib/dev-ports.mjs`), each checked first: one something else holds — on loopback or the wildcard address, since Windows and macOS let a loopback bind sit beside another app's wildcard listener and hide it — is refused, naming the holder and a free port. The API gets the proxy's port in its `Web` origins. Not part of the gate. |
| `dev-proxy.mjs` | The development front door on :3000 (loopback only; `--host` opts in to another address), mirroring `docker/Caddyfile`: `/api/*`, `/hubs/*`, `/hangfire*` and `/health` to the API, everything else to `next dev`, WebSocket upgrades piped for the hub and hot reload, `Host` kept, 502 when an upstream is down. Dependency-free; the pure parts are `lib/dev-proxy.mjs`. |
| `stack.mjs` | `pnpm stack up\|status\|down`: the app for a browser check during a review. It starts the API, `next dev` and the dev proxy detached, each on the first free port from its usual default, so they never collide with a developer's `pnpm dev`. The API's Web origins name the proxy's port. `up` returns once `/health` reports this checkout and the proxy serves a page, records the pids and URLs in `.agent-runs/stack.json` (a live stack of this checkout younger than `AGENT_STACK_MAX_MINUTES` is reused while its API's record says it serves the current source — otherwise it is replaced, on the same ports where they are free), and on failure writes `.agent-runs/stack-failure.json`, so a review read from code can say why. `down` stops every process it started. One `up` runs at a time per checkout (`.agent-runs/stack.lock`). When another API of this checkout holds its `bin/`, the stack's API is built into `.agent-runs/stack-api-bin/` and runs from there, so it serves the current code; that API is recorded in `.agent-runs/api-<port>.json` like one `serve-api.mjs` starts. Needs PostgreSQL and Redis already up. The shared pieces with `dev.mjs` are in `lib/dev-stack.mjs`. |
| `stop-api.mjs` | Stops this checkout's running API (anything running from an app's `Source/bin/`), which on Windows locks the build output, and first the `dotnet watch` host of an app's project (`lib/api-process.mjs` `matchWatchHosts`), which would otherwise start that API again. The gate runs it before `dotnet build`; `pnpm stop:api`. |
| `stop-app.mjs` | `pnpm stop` (`--list` to look): stops this checkout's whole running app with one process listing — `pnpm dev` with everything it started (found through the `.agent-runs/dev-run-<pid>.json` record `dev.mjs` keeps, since pnpm starts it by a relative path; a record is acted on only while its pid is still `dev.mjs`), a dev proxy, `serve-api.mjs` or `next dev` started by hand (`lib/dev-stack.mjs` `isAppProcessOf`), the `dotnet watch` host of an app's project and the API running from its `Source/bin/`, and the browser-check stack (`stack.mjs down`) when one is recorded. Containers are left running. |
| `gh-token.mjs` | Prints the token of the chosen account — `git config agentic.githubAccount`, else `project.githubAccount` — from `gh auth token --user` (nothing, exit 0, when none is chosen or it is not signed in here) — what `.envrc` exports as `GH_TOKEN`; the SessionStart hook `.claude/hooks/gh-account.mjs` does the same for Claude Code through `lib/gh-account.mjs`. |
| `pg-ready.mjs` | Whether PostgreSQL accepts connections — the dependency probe for verify and the stack. |
| `redis-ready.mjs` | Whether the Redis in `ConnectionStrings:Redis` accepts a TCP connection — the same probe, for the session store. |
| `mcp/` | The MCP servers `.mcp.json` starts (`postgres`, `redis`, `playwright`), each one pinned. The Playwright wrapper writes to `.playwright-mcp/<branch>/interactive/` (`screenshotDir`). The PostgreSQL and Redis wrappers read the app's development connection strings and pass them in the server's environment (`lib/mcp-connections.mjs`), so `.mcp.json` names no credential. Stdout is the MCP protocol: a wrapper writes only to stderr. |
| `smoke.mjs` | The live check: health, the OpenAPI document, and an anonymous caller refused. |
| `deploy-vps.mjs` | `pnpm deploy:vps`: puts the app on a Linux server behind Coolify over SSH, from any OS. Uploads `deploy/vps/remote.sh` (POSIX sh, run as root) and runs its `check`/`prepare`/`deploy` phases; the pure parts are `lib/deploy-vps.mjs`. A project whose `docker-compose.coolify.yml` hands the API no `TENANT_URL_TEMPLATE` (the user-facing template's overlay) deploys in single-domain mode (`siteModeOf`, `SITE_MODE=single` to `remote.sh`): the site at the domain, `--www` adding a redirecting `www.`, with no platform subdomain, tenants' router, wildcard DNS or DNS-01. Not part of the gate, and never run by an agent: `hooks.deniedCommands` refuses it, so only the owner deploys. |
| `lib/` | The pure parts: the department map (`departments.mjs`), the Codex and OpenCode copies of `.claude/` and their configuration (`agents-sync.mjs`, `harness-config.mjs`), cross-platform process helpers and tree killing (`proc.mjs`), open specs and their status (`specs.mjs`), remote and PR URLs (`remote.mjs`), the config and its validation (`project-config.mjs`), changed-path listing (`changed-paths.mjs`), the services the stack needs before it starts (`dependencies.mjs`), a running API's record and source fingerprint (`api-freshness.mjs`), what a line of `dotnet watch` output says happened (`watch-output.mjs`), which gate steps a diff reaches (`gate-scope.mjs`), the gate's step report verify reads (`gate-report.mjs`), the API and stack process checks (`api-identity.mjs`, `api-process.mjs`, `dev-stack.mjs`, `dev-ports.mjs`, `dev-proxy.mjs`), the MCP wrappers' connection strings and screenshot folder (`mcp-connections.mjs`), the gh account (`gh-account.mjs`) and the deploy (`deploy-vps.mjs`). |

**Two kinds of file live here.** The generic tooling — everything above except `gate`, `serve-api`, `api-fresh`, `dev`, `dev-proxy`, `stack`, `deploy`,
`stop-api`, `stop-app`, `pg-ready`, `redis-ready` and `smoke` — knows nothing about the stack; it asks `lib/project-config.mjs`,
which reads `agentic.config.json`. Those twelve are the stack-specific half: they are what the
config's commands name, and they are where a change to how this repository builds or runs
belongs.

**Every child process goes through `lib/proc.mjs`.** `pnpm` is a `.cmd` shim on Windows, and
`which`, `sleep` and process groups do not exist there; a script that spawns them directly
works on one machine and silently fails on the next.

## Rules

- **No model calls.** Everything here must run for free and give the same answer twice.
- **Exit codes are the interface.** `0` worked, `1` failed. A caller that cannot tell "failed"
  from "never verified" will report the wrong thing.
- **A required check that could not run is a failure.** Never a pass with a footnote.
- **The scripts never read `.env`.** Flags come from the environment the caller already has. Two exceptions, both
  through `readDotenvValues` and so reading only the variables they name, nothing else in the file:
  `deploy-vps.mjs` takes `GODADDY_API_KEY` and `GODADDY_API_SECRET` when neither the flag nor the
  environment gives them, and is owner-run only; `dev.mjs` takes `DEV_PROXY_PORT`, `DEV_WEB_PORT` and
  `DEV_API_PORT` (`lib/dev-ports.mjs`) when the environment does not. Nothing else (`verify.mjs` included) reads it.
- **Pure helpers get unit tests** under the test roots, so `lib/` stays honest. A helper with
  branching logic and no test will be wrong within a month.
