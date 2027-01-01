# Development

## Commands

Backend:

```sh
dotnet tool restore                 # restores dotnet-ef pinned in .config/dotnet-tools.json
dotnet build EasyForNet.slnx
dotnet ef migrations add <Name> --project src/backend/Source
dotnet ef database update --project src/backend/Source
dotnet run --project src/backend/Source   # needs PostgreSQL and Redis (ConnectionStrings:Redis)
pnpm dev                                 # from the repository root: the whole app — PostgreSQL + Redis (Docker), the API on :5000, then the web app (next dev on :3001) behind the dev proxy on :3000 once the API's /health answers; open http://app.localhost:3000 or http://default.localhost:3000. The API runs under `dotnet watch`: an edit hot reload can apply reaches it at once, and one it cannot apply — or one to code that runs only at startup (a feature's `AddServices`, an endpoint's `Configure`, a validator; `HotReload/StartupCodeReloadHandler.cs` names the types the host builds once at startup) — restarts it by itself (scripts/dev.mjs, scripts/serve-api.mjs, scripts/dev-proxy.mjs; --no-docker, --api-only, --web-only, --no-watch for a plain `dotnet run`); ports: DEV_PROXY_PORT / DEV_WEB_PORT / DEV_API_PORT in the root .env; a port something else holds is refused with a free one to move to, and if another checkout's or app's API answers on the API's port while this one starts, the command says so, stops everything and exits 1
pnpm stop:api                            # from the repository root: stop this checkout's running API, and the `dotnet watch` host that would start it again, before a build (it locks bin/ on Windows); a running `pnpm dev` ends with its API
pnpm stop                                # from the repository root: stop this checkout's whole running app — `pnpm dev` (any mode), the dev proxy, `next dev`, the browser-check stack and the API with its `dotnet watch` host (scripts/stop-app.mjs)
pnpm stack up|status|down                # from the repository root: the app for a browser check — API, next dev and dev proxy, detached on free ports (scripts/stack.mjs); `down` stops it, leaves alone and names a recorded process that is no longer its own, and exits 1 when something would not stop
docker compose up -d                     # from the repository root: PostgreSQL + Redis for development (docker-compose.yml)
pnpm deploy:vps --host <ip> --domain <domain> --email <email>         # deploy to a VPS through Coolify: the platform at app.<domain> (--platform-subdomain <label> for <label>.<domain>), every tenant at <tenant>.<domain> (DNS: A for the platform host and A *.<domain>; --dns-provider/--dns-token for a DNS-01 wildcard certificate) (scripts/deploy-vps.mjs + scripts/deploy/vps/remote.sh, docker-compose.coolify.yml); the Coolify dashboard is closed on the server and reached through the `ssh -L 8000:localhost:8000` tunnel the deploy prints, and passwords stay in root-only files under /root/.efn-deploy/ on the server
```

Backend tests — **require a running PostgreSQL** matching `appsettings.Testing.json` (not Redis: the Testing host keeps sessions in memory); the Testing environment migrates and seeds the database on startup:

```sh
dotnet test --project src/backend/Tests
dotnet test --project src/backend/Tests --filter-class "*UserCreateTests"
dotnet test --project src/backend/Tests --filter-method "*UserCreateTests.Valid_Input"
```

Frontend (`src/frontend/web`, Node >= 24, pnpm 10):

```sh
pnpm install
pnpm dev
pnpm build
pnpm lint                           # eslint flat config
pnpm test                           # vitest run
pnpm exec vitest run lib/utils/redirect.test.ts
```

Everything at once, from the repository root (the gate needs PostgreSQL running; the live check also needs Redis):

```sh
pnpm gate                           # build, backend tests, web lint/tsc/vitest, tooling tests, next build
pnpm gate --fast                    # the same without the production web build
pnpm gate --changed --plan          # which steps the working tree's changes reach, without running them
pnpm verify --autostart             # the gate steps the diff reaches, plus the live API smoke check when src/backend/Source changed
pnpm verify --full                  # the same with every gate step
pnpm audit:deps                     # known vulnerabilities in the npm and NuGet packages: high and critical fail (needs the network)
```

`pnpm audit:deps` is not part of the gate or `verify`, so a new advisory never turns an unrelated change red. An advisory with no usable fix is accepted for a while in `audit.accepted` of `agentic.config.json` (`id`, `reason`, `expires`), and fails again after that date.

GitHub Actions runs the same checks on every pull request and on `main` (`.github/workflows/`): `ci.yml` runs `pnpm gate --only api|web|engine` as three parallel jobs, the API one against a PostgreSQL service container named by environment variables, and a fourth that builds every tracked `Dockerfile` with its own directory as the context, which the gate never does; `audit.yml` runs `pnpm audit:deps`, weekly too. Every action is pinned to a full commit SHA with its version in a comment; `scripts/tests/workflows.test.mjs` holds the files to it. The API job needs the initial migration committed: the backend tests build their database from it.

`.github/dependabot.yml` has Dependabot propose npm, NuGet, Dockerfile, compose and Actions updates weekly: minor and patch together in one pull request per ecosystem, a major on its own. A new project, Dockerfile or compose file is added to its list, which `scripts/tests/dependabot.test.mjs` checks. Postgres and caddy are each named in a Dockerfile under `docker/` and in the compose files, which are two ecosystems, so their updates arrive as two pull requests that must be combined on one branch: `scripts/tests/backup.test.mjs` fails either one alone. It names the tags too, so a major also edits that test. `dependabot.yml` ignores PostgreSQL and Node image majors, which are moved by hand: a PostgreSQL one needs a data migration first and also changes the service image in `ci.yml`, a Node one also changes `node-version` in the workflows.

`verify` gets the API for the live check from `scripts/local-api.mjs up` and stops it with `down` (`verify.service` in `agentic.config.json`). `up` first runs `scripts/pg-ready.mjs` and `scripts/redis-ready.mjs` (a TCP probe of `ConnectionStrings:Redis`), listed under `verify.service.dependsOn`: a probe that exits other than 0 means the service is down, and `up` fails. It never uses a stale API: every script that starts one records it in `.agent-runs/api-<port>.json` with its app, its pid and a fingerprint of the backend source it serves (`scripts/lib/api-freshness.mjs`). An API already on the port is used only when it runs from this checkout and its record says it is the app's, on the current source. One the source has moved past is stopped, by force after 5 seconds when it ignores being told to, and replaced on the same port; any other, such as one with no record, is left running and `up` starts its own on the next free port. While a running API holds the app's build output, as under `pnpm dev`, the one `up` or `pnpm stack up` starts is built into `.agent-runs/api-bin/<app>/` and runs from there. An API that dies while starting fails the check at once, with the end of its log (`.agent-runs/api-<port>.log`). The check runs once for each app in `apps` the change touches, one after the other, a file outside every app counting for them all; the API started for it is stopped afterwards, and one that does not stop fails the run. `--keep-stack` leaves it running and prints the command that stops it. Without `--autostart` only a running API is used. `--api <url>` checks the local API at that address and starts nothing, so an app whose local API is not there fails. `pnpm stack up` checks its recorded stack the same way before reusing it.

## Git worktrees

Several worktrees can build, test and run at once, each on its own data:

```sh
git worktree add ../users -b feat/users
cd ../users && pnpm worktree:setup       # once per worktree; safe to run again (--no-install skips the web packages)
git worktree remove ../users             # when done, then, from any other checkout:
pnpm worktree:clean                      # drop the databases of worktrees that are gone (--list only shows them)
```

`worktree:setup` copies the git-ignored settings from the main checkout and gives the worktree its own
development and test databases, Redis key prefix and ports, which it prints. It never picks a port that browsers and Node's `fetch` refuse to
connect to, such as 5060; a worktree that has one gets new ports when it runs again. The new development database is
migrated and seeded when the API first starts, so it holds the seeded accounts and none of the main checkout's
data. PostgreSQL and Redis themselves are shared, so `docker compose down` in any checkout stops them for all.

A browser keeps one set of cookies per host whatever the port, so signing in to one worktree's app signs the
same browser out of another's at that host. Use a private window or a second profile to be signed in to both.

## GitHub account

`gh` acts as the account chosen with `git config agentic.githubAccount <login>`, else
`project.githubAccount` in `agentic.config.json`, else the globally active one. Claude Code and OpenCode
pick it up by themselves; start Codex with `pnpm agent codex`. Never run `gh auth switch`. Terminal setup is
in `README.md` under "GitHub account".

## MCP servers

Every agent gets three MCP servers, each started through a wrapper in `scripts/mcp/`. Each agent has its own
configuration format, so they are listed three times: `.mcp.json` (Claude Code), `.codex/config.toml` and
`opencode.json`; `scripts/tests/agent-setup.test.mjs` fails when the three differ. No file names a
credential: the PostgreSQL and Redis wrappers read the connection strings from
`src/backend/Source/appsettings.Development.json` and pass them in the server's environment, never in argv.

- **`postgres`**: Postgres MCP Pro in `restricted` mode, which means read-only transactions with a time limit. SQL sent through MCP is not seen by `scripts/guard.mjs`, so this mode is the only thing refusing a write. Schema changes still go through EF migrations.
- **`redis`**: the official Redis MCP server. It has no read-only mode, so every tool that writes (`set`, `delete`, `expire`, …) must never be called. Each agent's configuration turns those tools off; an upgrade that adds one adds it to all three. This matters since this Redis holds the API's sessions.
- **`playwright`**: Microsoft's Playwright MCP, headless (`--headless`), with a fresh profile each session (`--isolated`) and its output in the git-ignored `.playwright-mcp/`. It reaches the app on the hosts below once `pnpm dev` runs. A browser check ends with `browser_close`, so the browser does not hold memory for the rest of the session; the next browser call starts a fresh one.

The PostgreSQL and Redis servers need `uv` (`uvx`) on the PATH, and a wrapper that cannot start says why on stderr.
