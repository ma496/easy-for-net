# AGENTS.md

This file guides a coding agent working in this repository: Claude Code (whose `CLAUDE.md` imports
this file and adds what only Claude Code has), Codex and OpenCode alike.

**Nested guides.** A directory below may carry its own `AGENTS.md` with rules for the files in it.
Not every agent loads those by itself, so read the one that applies before changing files there:

- `.claude/AGENTS.md`: the agentic layer (agents, commands, skills, hooks, memory).
- `scripts/AGENTS.md`: the tooling scripts and their rules.
- `src/<template>/frontend/web/AGENTS.md`: the Next.js version notice for the web app.

**One source, three harnesses.** `.claude/` (skills, agents, commands) is the one place they are
edited. `pnpm agents:sync` writes a copy for each harness `harnesses.enabled` in
`agentic.config.json` turns on (both here; Claude Code is always on) — for Codex `.agents/skills/`
(every skill, and each command as a skill Codex runs as `$<command>`; no other harness gets the
command skills), `.codex/agents/` and `.codex/hooks.json`; for OpenCode `.opencode/agents/`,
`.opencode/commands/` and its plugin — and always the manifest `.agents-sync.json` (the files the
sync owns) and Claude Code's denied MCP tools. `pnpm agents:enable <codex|opencode>` and
`pnpm agents:disable …` change that list and run the sync, which writes or removes the harness's
files. `pnpm agents:sync --check`, a gate step, fails when a copy no longer matches. Never edit a
copy: change the source under `.claude/` (or, for the Codex hooks file and the OpenCode plugin,
under `scripts/agents/harness-files/`), run `pnpm agents:sync` and commit both.

## What this repository is

Two coupled deliverables live here:

- `src/<template>/` — the **project templates**, each an ASP.NET 11 (FastEndpoints) backend (`backend/{Source,Tests}`) and a Next.js 16 frontend (`frontend/web`). Each is a working application, but its primary purpose is to be the source that gets copied into new projects. `src/multi-tenant` is the multi-tenant SaaS (tenants, editions, feature management) that the rest of this file describes and the default template.
- `tool/EasyForNetTool` — the **`dotnet efn` CLI** (packaged as `EasyForNetTool`, command `dotnet-efn`). `efn cp -n <name> [-t <template>]` clones `https://github.com/ma496/EasyForNet.git` into `%LOCALAPPDATA%/EasyForNet/Templates/<version>`, checks out the tag `v{tool version}`, copies `src/<template>/backend` and `src/<template>/frontend/web` to the generated project's `src/backend` and `src/frontend/web` — a generated project has the same layout whichever template it came from — and rewrites namespaces/project names (see `Generator/CreateProjectGenerator.cs`, `ProjectTemplate.cs`, `NamespaceRewriter.cs`).

Consequences to keep in mind when editing:

- Changes under `src/` ship to every newly scaffolded project, so keep the templates generic (no project-specific hardcoding). The templates share no code: each must stand alone when generated, so a fix that applies to both is made in both.
- **`apps` in `agentic.config.json` lists the templates' paths** (one entry per template, the first the default). The stack scripts (`gate`, `dev`, `serve-api`, `api-fresh`, `stop-api`, `pg-ready`, `redis-ready`) read their paths from it — `gate` runs each app's backend and web steps, suffixed `[<app>]`, and the others take `--app <name>` or `EFN_APP` — and the generator rewrites it to the single `src/backend` + `src/frontend/web` entry of a generated project (`WriteAppsAsync`). Department, skill and convention patterns are written `^src/(?:[^/]+/)?backend/…` so the same pattern matches both layouts and ships unchanged; shipped skills and agents name the generated layout (`src/backend/...`).
- A template may carry `src/<template>/overlay/`, whose files replace the shared root files at the same path in a generated project (`ApplyOverlay`), and `ProjectTemplate` names the skills it leaves out and the embedded `AGENTS.md`/`README.md` it is given.
- The tool resolves the template by **git tag matching its own version**. `publish-package.sh` enforces this: clean working tree → run tool tests → write the version into `EasyForNetTool.csproj` (the version's one source) → `dotnet pack` → commit `Bump version to $VERSION`, tag it `v$VERSION`, push branch and tag. The pushed tag starts `.github/workflows/publish.yml`, which checks the tag against the project file, runs the tool tests, packs and pushes to NuGet.
- `CreateProjectGenerator` copies an explicit list of root files/directories (`.editorconfig`, `.gitignore`, `.gitattributes`, `global.json`, `package.json`, `agentic.config.json`, `docker-compose.yml`, `docker-compose.prod.yml`, `docker-compose.coolify.yml`, `.env.docker.example`, `.mcp.json`, `.envrc`, `docker`, `.config`, `.vscode`, `.github/workflows/ci.yml` and `audit.yml` (`CopyWorkflows` names them, so `template.yml` and any new workflow stay here unless added; `.github/dependabot.yml` is written from the embedded `project-dependabot.yml`, for the generated layout, and nothing else under `.github` ships), `scripts`, `.claude` minus the `new-project` and `template-maintenance` skills, `memory/lessons` and the template's excluded skills, the sync manifest `.agents-sync.json`, and the Codex and OpenCode copies of the harnesses `efn cp --harness` (`-H`: `claude`, the default, `codex`, `opencode` or `all`) chose — `.agents` and `.codex` for Codex, `.opencode` and `opencode.json` for OpenCode — with the same exclusions (`CopyAgentLayer`; the overlay's copies follow the same choice, the sync manifest then forgets the files left out, `PruneSyncManifestAsync`, and `harnesses.enabled` names the choice, `WriteHarnessesAsync`), an `AGENTS.md` and a `README.md` written from the template's embedded pair (`new-project-agents.md` / `new-project-readme.md` for multi-tenant, `user-facing-agents.md` / `user-facing-readme.md` for user-facing — an architecture change made in a template is written into its embedded `AGENTS.md` too — keeping only the `<!-- efn:harness:codex|opencode|any|none -->` regions of the chosen harnesses, `ApplyHarnessRegions`), a `CLAUDE.md` from the shared `project-claude.md`, which imports `AGENTS.md` and adds what only Claude Code has, and a root `.env` written from `.env.docker.example` with the project's names, fresh random secrets and development PostgreSQL/Redis ports — 5432/6379 unless something on the machine already holds them, then the next free ones, written into the connection strings too (`DevPorts`)), then lays out `specs/` with only its `README.md` and `TEMPLATE.md` (`CopySpecsSkeleton`; the git-ignored `.tasks/` and `.claude/memory/lessons/` appear when they are first written, and no `.gitkeep` is ever copied) — this repository's own specs, build records and lessons never ship — and finally makes the project a git repository with one commit (a missing git or a refused commit is reported, never fatal). If a new root-level file should reach generated projects, it must be added to that list. Inside `.claude` the rule inverts: exclusion is by directory *name* at any depth, so anything added under `.claude` ships with no generator change. Markdown under `.claude`, and markdown and TOML under its copies, is rewritten on copy (`Backend.` → the new root namespace, `EasyForNet.slnx` → `<Name>.slnx`, `RewriteAgentDocsAsync`), so keep namespace references there in that qualified form; any other file type is copied byte-for-byte. The copies are the committed ones (no Node runs at generation), so a template's overlay carries the copies of the `.claude` files it replaces: `pnpm agents:sync` writes them into `src/<template>/overlay/` beside their sources, and `AgentLayerTests` lays out each template's agentic layer as the generator does and runs `agents:sync --check` in it.
- Migrations are deliberately **not** copied into generated projects (`CopyDirectory(..., ["Migrations"])`); new projects run `dotnet ef migrations add Initial` themselves.

## Commands

Backend (from the repository root):

```sh
dotnet tool restore                 # restores dotnet-ef 11 pinned in .config/dotnet-tools.json
dotnet build EasyForNet.slnx        # or dotnet build from src/multi-tenant/backend/Source
dotnet ef migrations add <Name> --project src/multi-tenant/backend/Source/Backend.csproj
dotnet ef database update --project src/multi-tenant/backend/Source/Backend.csproj
dotnet run --project src/multi-tenant/backend/Source/Backend.csproj   # needs PostgreSQL and Redis (ConnectionStrings:Redis)
pnpm dev                            # ports: DEV_PROXY_PORT (3000) / DEV_WEB_PORT (3001) / DEV_API_PORT (5000), from the environment or the root .env (scripts/lib/dev-ports.mjs); a port something else holds is refused, naming the holder and a free port, and the API's Web origins follow DEV_PROXY_PORT
pnpm dev                            # from the repository root: the whole app — PostgreSQL + Redis (Docker), the API on :5000, then the web app (next dev on :3001) behind the dev proxy on :3000 once the API's /health answers; open http://app.localhost:3000 or http://default.localhost:3000. The API runs under `dotnet watch`: an edit hot reload can apply reaches it at once, and one it cannot apply — or one to code that runs only at startup (a feature's `AddServices`, an endpoint's `Configure`, a validator; `HotReload/StartupCodeReloadHandler.cs` names the types the host builds once at startup) — restarts it by itself (scripts/dev.mjs, scripts/serve-api.mjs, scripts/dev-proxy.mjs; --no-docker, --api-only, --web-only, --no-watch for a plain `dotnet run`, --app <name> for another template)
pnpm stop:api                       # from the repository root: stop this checkout's running API, and the `dotnet watch` host that would start it again, before a build (it locks bin/ on Windows)
pnpm stop                           # from the repository root: stop this checkout's whole running app — `pnpm dev` (any mode), the dev proxy, `next dev`, the browser-check stack and the API with its `dotnet watch` host (scripts/stop-app.mjs)
pnpm stack up|status|down           # from the repository root: the app for a browser check — API, next dev and dev proxy, detached on free ports (scripts/stack.mjs); `down` stops it
docker compose up -d                # from the repository root: PostgreSQL + Redis for development (docker-compose.yml)
pnpm deploy:vps --host <ip> --domain <domain> --email <email>         # deploy to a VPS through Coolify: the platform at app.<domain> (--platform-subdomain <label> for <label>.<domain>), every tenant at <tenant>.<domain> (DNS: A for the platform host and A *.<domain>; --dns-provider/--dns-token for a DNS-01 wildcard certificate); a single-domain project (a user-facing one, whose docker-compose.coolify.yml names no TENANT_URL_TEMPLATE) is served at <domain> itself instead, with --www adding www.<domain> as a redirect (DNS: A for the domain, and for www) (scripts/deploy-vps.mjs + scripts/deploy/vps/remote.sh, docker-compose.coolify.yml); the Coolify dashboard is closed on the server and reached through the `ssh -L 8000:localhost:8000` tunnel the deploy prints, and passwords stay in root-only files under /root/.efn-deploy/ on the server
```

Backend tests (`src/multi-tenant/backend/Tests`) — **require a running PostgreSQL** matching `appsettings.Testing.json` (not Redis: the Testing host keeps sessions in memory); the Testing environment migrates and seeds on startup:

```sh
dotnet test --project src/multi-tenant/backend/Tests/Backend.Tests.csproj
dotnet test --project src/multi-tenant/backend/Tests/Backend.Tests.csproj --filter-class "*UserCreateTests"
dotnet test --project src/multi-tenant/backend/Tests/Backend.Tests.csproj --filter-method "*UserCreateTests.Valid_Input"
```

Frontend (`src/multi-tenant/frontend/web`, Node >= 24, pnpm 10):

```sh
pnpm install
pnpm dev
pnpm build
pnpm lint                           # eslint flat config
pnpm test                           # vitest run
pnpm exec vitest run lib/utils/redirect.test.ts
```

Tool:

```sh
dotnet test --project tool/EasyForNetTool.Tests/EasyForNetTool.Tests.csproj
./publish-package.sh                # interactive: version prompt, then pushes the tag publish.yml publishes to NuGet
```

Everything at once, from the repository root (the gate needs PostgreSQL running; the live check also needs Redis):

```sh
pnpm gate                           # build, backend + tool tests, web lint/tsc/vitest, engine + hook tests, next build
pnpm gate --fast                    # the same without the production web build
pnpm gate --changed --plan          # which steps the working tree's changes reach, without running them
pnpm verify --autostart             # the gate steps the diff reaches, plus the live API smoke check when an API's Source changed
pnpm verify --full                  # the same with every gate step
pnpm audit:deps                     # known vulnerabilities in the npm and NuGet packages: high and critical fail (needs the network)
```

`pnpm audit:deps` is not part of the gate or `verify`, so a new advisory never turns an unrelated change red. An advisory with no usable fix is accepted for a while in `audit.accepted` of `agentic.config.json` (`id`, `reason`, `expires`), and fails again after that date.

GitHub Actions runs the same checks on every pull request and on `main` (`.github/workflows/`): `ci.yml` runs `pnpm gate --only api|web|engine` as three parallel jobs, the API one against a PostgreSQL service container named by environment variables, and a fourth that builds every tracked `Dockerfile` with its own directory as the context, which the gate never does; `audit.yml` runs `pnpm audit:deps`, weekly too. `template.yml`, which generated projects do not get, generates a project from each template with the tool and the templates of the commit under test, then builds the solution, adds the `Initial` migration, runs the backend tests against the project's own `docker compose` PostgreSQL, and type-checks and builds the web app; a new template joins its matrix, which `CopyWorkflowsTests` checks. `publish.yml`, which they do not get either, runs only on a pushed `v*.*.*` tag and publishes the tool through NuGet Trusted Publishing, with no stored key: the nuget.org policy names the repository, that file and the `nuget` environment. Every action is pinned to a full commit SHA with its version in a comment; `scripts/tests/workflows.test.mjs` holds the files to it.

`.github/dependabot.yml` has Dependabot propose npm, NuGet, Dockerfile, compose and Actions updates weekly: minor and patch together in one pull request per ecosystem, a major on its own, both templates moving together. A new project, Dockerfile or compose file is added to its list, which `scripts/tests/dependabot.test.mjs` checks. Postgres and caddy are each named in a Dockerfile under `docker/` and in the compose files, which are two ecosystems, so their updates arrive as two pull requests that must be combined on one branch: `scripts/tests/backup.test.mjs` fails either one alone. It names the tags too, so a major also edits that test. `dependabot.yml` ignores PostgreSQL and Node image majors, which are moved by hand: a PostgreSQL one needs a data migration first and also changes the service image in `ci.yml`, a Node one also changes `node-version` in the workflows.

`verify` runs `gate.mjs --changed`: each gate step names the paths that can break it, only the steps a changed path reaches run, a documentation-only diff runs none (except markdown under `.claude/commands`, `agents` and `skills`, and any `AGENTS.md`, which the engine tests read), and a changed path no step watches (and `INERT` in `gate.mjs` does not name) runs them all. A new file type or top-level directory that a suite reads belongs in that step's `watches`.

The API that `verify` starts for the live check waits on `scripts/pg-ready.mjs` and `scripts/redis-ready.mjs` (a TCP probe of `ConnectionStrings:Redis`), both listed under `verify.service.dependsOn` in `agentic.config.json`. It never reuses a stale API: every script that starts one records it in `.agent-runs/api-<port>.json` with its pid and a fingerprint of the backend source it serves (`scripts/lib/api-freshness.mjs`), and before adopting an API already running on its port, `verify` asks `scripts/api-fresh.mjs` (`verify.service.freshness`) — one the source has moved past is stopped and replaced on the same port, and one with no record is never adopted. `pnpm stack up` checks its recorded stack the same way before reusing it.

## GitHub account

Each developer chooses the account `gh` acts as in their clone with `git config agentic.githubAccount <login>` (never committed; `--global` or an `includeIf` block works too), falling back to the shared `project.githubAccount` in `agentic.config.json` (`null` here) and, with neither, to whatever account `gh auth switch` made active globally. The chosen account's token, read from the OS keyring by `gh auth token --user` (`scripts/gh-token.mjs`, `scripts/lib/gh-account.mjs`), is exported as `GH_TOKEN`. Each agent harness has its own way of putting it in the session's environment, so every shell command of the session uses it (`pnpm pr` included): Claude Code's SessionStart hook (see `CLAUDE.md`), OpenCode's project plugin for each shell it starts, and for Codex the launcher `pnpm agent codex [its arguments]` (`pnpm agent opencode` works too), which starts the harness with `GH_TOKEN` in its environment, as direnv's `.envrc` does for a terminal; when that account is not signed in to `gh` on the machine, `gh` stays on the global account. Terminal setup (direnv's `.envrc`, the PowerShell profile hook) is in `tool/EasyForNetTool/new-project-readme.md` (the README a generated project gets) under "GitHub account" — never switch the global account with `gh auth switch`.

## MCP servers

`.mcp.json` gives every session three MCP servers (in Claude Code, enabled for the project by `enabledMcpjsonServers` in `.claude/settings.json`; Codex and OpenCode get the same servers from `.codex/config.toml` and `opencode.json`, which `pnpm agents:sync` writes from it). Each one starts through a wrapper in `scripts/mcp/`, named by a path relative to the repository root, so start the harness there. The connection-reading helpers are in `scripts/lib/mcp-connections.mjs`, and `scripts/tests/mcp-connections.test.mjs` holds the file to these rules. `.mcp.json` itself names no credential: at start-up, the PostgreSQL and Redis wrappers read the connection strings from the app's `appsettings.Development.json` (`EFN_APP` picks the app) and pass them in the server's environment, never in argv.

- **`postgres`**: Postgres MCP Pro in `restricted` mode, which means read-only transactions with a time limit. SQL sent through MCP is not seen by `guard-bash.mjs`, so this mode is the only thing refusing a write. Schema changes still go through EF migrations.
- **`redis`**: the official Redis MCP server. It has no read-only mode, so every tool that writes (`set`, `delete`, `expire`, …) must never be called. They are listed once, in `hooks.deniedMcpTools` in `agentic.config.json`, and `pnpm agents:sync` writes that list into each harness: Claude Code's `permissions.deny`, Codex's `disabled_tools` in `.codex/config.toml` and OpenCode's rules in `opencode.json`, so none of them offers the tool. This matters since this Redis holds the API's sessions. An upgrade that adds a writing tool adds it to that list, then runs `pnpm agents:sync`.
- **`playwright`**: Microsoft's Playwright MCP, headless (`--headless`), with a fresh profile each session (`--isolated`) and its output in the git-ignored `.playwright-mcp/`. It reaches the app on the hosts below once `pnpm dev` runs. A browser check ends with `browser_close`, so the browser does not hold memory for the rest of the session; the next browser call starts a fresh one.

Each wrapper pins its server's version. The PostgreSQL and Redis servers need `uv` (`uvx`) on the PATH, and a wrapper that cannot start says why on stderr.

## Local sign-in (browser testing)

`DataSeeder` creates two accounts on first run. Locally (Development and Testing) both use the password `Admin#123`:

| Account | What it is | Sign in at | Password |
|---|---|---|---|
| `admin` | the platform account (`IsPlatform`, no membership) | `http://app.localhost:3000` | `Admin#123` |
| `tenantadmin` | the Default tenant's administrator | `http://default.localhost:3000` | `Admin#123` |

The password comes from the `Seed` section of the appsettings files (`PlatformAdminPassword`, `TenantAdminPassword`) and is applied only when an account is created. A generated project gets the same local password (`CreateProjectGenerator.LocalAdminPassword`) and the same table in its `AGENTS.md`. Production seeds both accounts with the random `SEED_ADMIN_PASSWORD` from the root `.env` (written by the generator, or by `scripts/deploy/vps/remote.sh` when it is empty), and the API refuses to start on `Admin#123` outside Development/Testing.

## Spec-driven development

Work is described in `specs/` and built **interactively**, in an agent session, with three
commands. The spec file holds the design and a `Status:` line (`draft` → `planned` → `building` →
`done`). Its tasks are one file each in the git-ignored `.tasks/`:
- `doing/<spec>/<NN>-<slug>.md` while planned;
- `done/<spec>/` once committed;
- `failed/<spec>/` when a build stopped on it, with a `## Failure` section saying why.

Nothing builds a spec on its own. `specs/README.md` says what makes a spec work and shows the task-file
shape, and `specs/TEMPLATE.md` is a worked example.

```text
/spec <what you want built>     # read the code, ask what changes the work, write specs/<name>.md (draft)
/spec-plan specs/<name>.md      # split it into ordered task files under .tasks/doing/<name>/ (planned)
/spec-build specs/<name>.md     # build every open task in order, committing each and moving it to .tasks/done/ (building → done)
```

```sh
pnpm owes                           # which reviews and skills the working tree's change owes
pnpm pr                             # the pull-request URL for the current branch
```

- **`/spec-build` runs `/feature`'s stages for each task.** `ui-ux-reviewer` designs a screen first;
  `data-engineer`, `backend-engineer` and `frontend-engineer` build their areas (one task covers a
  feature's API and its screen, the data and backend engineers finishing before the frontend engineer
  builds against what they produced); then `pnpm verify --autostart --scope working`; then every reviewer
  `pnpm owes` names (`qa-engineer` and `code-reviewer` always, unless the diff is markdown outside
  `.claude/` alone, `exceptWhenOnly`; `security-reviewer` and `ui-ux-reviewer` when their paths changed).
  Each CHANGES NEEDED is fixed and sent back to its reviewer before the commit. A task is committed
  through the `commit` skill with a `Task: <spec>/<NN>` trailer. `git log --grep "Task: <spec>/"` lists
  what a spec produced. That is the shared record, since `.tasks/` is never committed, and `/spec-build`
  counts every task with such a commit as done. It stops on a red verify it cannot fix, a finding that
  needs a scope change or a missing decision. When it stops, it moves the task to `.tasks/failed/`.
  Running it again resumes at the first open task, a failed one included.
- **A changed screen is looked at, in the browser.** `ui-ux-reviewer`'s review is `"browser": "required"`:
  when the diff owes it, the session runs `pnpm stack up` just before the reviews — the API, `next dev`
  and the dev proxy, detached on free ports — and `pnpm stack down` as soon as they have reported. The
  session has one browser, so the UI reviewer goes first, on its own, and the rest of the reviewers (with
  `qa-engineer`, which may use the browser for a flow a person walks through) follow once it has
  reported. Its review opens the page, takes a screenshot and closes the browser, or says in its own
  words `BROWSER: NOT NEEDED — <reason>` when nothing renders differently. A page is reviewed from code
  only when `pnpm stack up` failed, and the review says so. Screenshots land in
  `.playwright-mcp/<branch>/interactive/`.
- **`agentic.config.json` is the one project-specific file.** It names the conventions, the
  departments (which agent owns which paths, which `pnpm owes` reads), the skills a diff owes, the gate
  and live checks, the service verify starts, and the hook rules. `scripts/lib/project-config.mjs`
  reads it. The rest of `scripts/` is stack-agnostic, except `gate.mjs`, `audit.mjs`, `serve-api.mjs`, `api-fresh.mjs`,
  `stack.mjs`, `stop-api.mjs`, `stop-app.mjs`, `pg-ready.mjs`, `redis-ready.mjs` and `smoke.mjs`, which are
  how this stack builds, runs and is audited.
- **Solo or team** is `project.workflow`. `solo` (the default) builds on whatever branch is checked
  out, the base branch included. `team` builds nothing on the base branch: each spec is written and
  built on a branch of its own and reaches the base through a pull request, and the guard refuses a
  commit on the base branch. Pull requests go to `project.baseBranch` (else `origin/HEAD`). Nothing
  here pushes to a protected branch or merges.
- **In Claude Code every agent runs on `opus`**, the alias for the newest Opus, through its `model:`
  line in `.claude/agents/`.
- **Guards run in every permission mode, in Claude Code, Codex and OpenCode.** Codex runs them through `.codex/hooks.json` once the project is
  trusted and its hooks are reviewed in `/hooks`; it reads files through the shell, which the shell
  guard covers. OpenCode runs them through the project plugin `.opencode/plugins/efn-guards.js`.
  They refuse the following, and you never attempt any of it; a neighbouring command they
  allow (`cat .env.example`, `git push -u origin feat/x`) is fine to run, so do not refuse it on a guess:
  - reading or writing `.env*` and the per-environment `appsettings.*.json`
  - edits to build output
  - `dotnet ef database drop` and destructive SQL
  - `git reset --hard` and its equivalents (`checkout -- .`, `restore .`, `stash clear`)
  - `git branch -D`, unless `hooks.allowBranchForceDelete` in `agentic.config.json` is `true` (on here, and written as off in a generated project); even then
    only for branches written out in the command, never a protected one
  - `git add -A` and force-pushes
  - pushes to a protected branch (and, in `team`, a commit on the base branch)
  - merging a pull request, by any route
  - a local `git merge`, unless `hooks.allowLocalMerge` is `true` (on here, and written as off in a generated project); even then not on
    a team's base branch
  - the VPS deploy (`pnpm deploy:vps`, through `hooks.deniedCommands`)

  In Claude Code these apply to the Bash and PowerShell tools alike, with git's global options
  (`git -C …`) seen through, and its Read and Grep tools are also refused the secret files. `pnpm test:hooks` holds a block
  case and a neighbouring allow case for each rule; add both when you add a rule.
- **Records.** A task's commit is its record; `docs/builds/` holds past build records.
  `.claude/memory/lessons/` is what earlier work learned the hard way; read the relevant one before an
  unfamiliar change. A lesson names no task, since the task that taught it means nothing to the
  unrelated ones that read it. `.agent-runs/` (git-ignored) holds the records `serve-api`, `stack` and
  `pnpm dev` keep about the processes they start.

## Architecture

The full write-ups are in [`docs/architecture/backend.md`](docs/architecture/backend.md) (vertical
slices, permissions, features/entitlements, settings, localization, data access, auth and sessions,
tenant hosts, errors, startup guards, backend tests) and
[`docs/architecture/frontend.md`](docs/architecture/frontend.md) (routing, the proxy, translations,
RTK Query, same-origin API, tenant hosts on the web). **Read the section for an area before changing
it.** The rules below hold everywhere and are kept here so they are never missed:

- **Vertical slices.** Each feature is `Features/<Feature>/{Core,Endpoints}`, one endpoint per file
  (endpoint, request, validator, response, mapper together); features are discovered by reflection,
  never registered in `Program.cs`. Global usings live in `Meta.cs`. `FeatureDependencyTests` fails a
  dependency on another feature's type unless it is `[AllowOutside]`.
- **Permissions are the only authorization input.** Constant in `Allow.cs` → definition (with its
  `PermissionScope`) in the slice's provider → mirror in the web app's `allow.ts`. A tenant-scoped
  operation is kept out of platform scope by a `Tenant`-scoped permission and nothing else.
  `User.IsPlatform` is the account's tier, never standing inside a tenant. Tenant-facing user queries
  go through `IUserService.TenantUsers()`: a tenant's administrators never see or manage a platform
  account.
- **Plan features (entitlements)** live in the tenancy slice; a new one is `FeatureNames.cs` → the
  slice's `FeaturesProvider` → `feature-names.ts`, and ships enabled by default. A feature-only gate is
  `featureChecker.CheckEnabledAsync(...)` in the handler, never an attribute; a permission that needs a
  plan declares `.RequireFeatures(...)`. A limit that counts something (seats) is checked under the tenant row lock, in the
  same transaction as what it counts (`TenantMembershipService`, `ReserveSeatAsync`).
- **Sessions hold everything but identity.** A token or auth cookie carries only `NameIdentifier` and
  `sid`; the rest is the `SessionRecord`, and nothing outside Identity touches `ISessionStore`. A new endpoint that changes what a session may do (activity, credentials,
  roles, a role's permissions, a membership, a tenant's status, plan or identifier) **must revoke**
  through `ISessionRevocationService.RevokeNowOrLaterAsync`, after the change commits; a new point that issues a session
  must go through `ISessionIssuer` and call `TokenService.RecordSessionTenant` and
  `TokenService.RecordSession` with the session and the `SecurityStamp` it was authorized under.
  An unreachable session store answers 503 `sessionStoreUnavailable`, never 401 or anonymous.
- **The host chooses the tenant, it never grants.** The web app never switches tenant in place (never
  calls `/tenants/switch` or `/tenants/exit`), never builds a tenant address from a domain written in
  the web app, and never redeems a sign-in ticket from a URL. Call it a *tenant*, never a *workspace*.
- **Errors** are `this.ThrowError(ErrorCodes.X)`, naming the code only, never an English message.
- **Settings** carry secrets in plaintext once resolved: never return one from another endpoint, log
  it, put it in an exception or pass it as a job argument. A setting naming where the server connects
  must be validated against internal addresses in its own validator, because every tenant
  administrator chooses it. A Hangfire job or an anonymous endpoint reads a setting with
  `GetAsync<T>(tenantId)` for an explicit target, never the caller's ambient scope.
- **Data access.** Read-only queries are `AsNoTracking()` and project with `Select`; every
  `Skip`/`Take` follows an `OrderBy` ending on a unique column; sortable list fields are whitelisted in
  the validator.
- **Web.** Every route is locale-prefixed; every translator call carries its English default after
  `||` and is imported from `@/i18n`; one `appApi`, extended with `injectEndpoints`, never a second
  `createApi`.
- **Tests.** Backend tests need PostgreSQL and run in parallel, one collection per class, so a test
  never depends on database state it did not create.

## Task guides

`.claude/skills/` holds step-by-step guides for the recurring tasks here. Consult the matching one before writing code; the skill listing names each one.

- User-facing template only: `seo` (public pages and the `Seo` slice; the multi-tenant template leaves it out, as the user-facing one leaves out `multi-tenancy` and `feature-management`)
- Committing: `commit` — stages deliberately and commits as the configured git user, with no co-author or attribution trailer
- Process: spec-driven development — `specs/README.md`, the `.claude/commands` (`/spec`, `/spec-plan`, `/spec-build`, `/orient`, `/feature`, `/fix`, `/check`, `/verify`, `/ship`, `/review-diff`, `/trace`, `/pr-msg`), and the agents in `.claude/agents`
- This repository and the CLI: `new-project` (scaffolding), `template-maintenance`

Every skill except those last two ships to generated projects, so keep them generic.
