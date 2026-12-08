# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this repository is

Two coupled deliverables live here:

- `src/<template>/` — the **project templates**, each an ASP.NET 10 (FastEndpoints) backend (`backend/{Source,Tests}`) and a Next.js 16 frontend (`frontend/web`). Each is a working application, but its primary purpose is to be the source that gets copied into new projects. `src/multi-tenant` is the multi-tenant SaaS (tenants, editions, feature management) that the rest of this file describes and the default template.
- `tool/EasyForNetTool` — the **`dotnet efn` CLI** (packaged as `EasyForNetTool`, command `dotnet-efn`). `efn cp -n <name> [-t <template>]` clones `https://github.com/ma496/EasyForNet.git` into `%LOCALAPPDATA%/EasyForNet/Templates/<version>`, checks out the tag `v{tool version}`, copies `src/<template>/backend` and `src/<template>/frontend/web` to the generated project's `src/backend` and `src/frontend/web` — a generated project has the same layout whichever template it came from — and rewrites namespaces/project names (see `Generator/CreateProjectGenerator.cs`, `ProjectTemplate.cs`, `NamespaceRewriter.cs`).

Consequences to keep in mind when editing:

- Changes under `src/` ship to every newly scaffolded project, so keep the templates generic (no project-specific hardcoding). The templates share no code: each must stand alone when generated, so a fix that applies to both is made in both.
- **`apps` in `agentic.config.json` lists the templates' paths** (one entry per template, the first the default). The stack scripts (`gate`, `dev`, `serve-api`, `api-fresh`, `stop-api`, `pg-ready`, `redis-ready`) read their paths from it — `gate` runs each app's backend and web steps, suffixed `[<app>]`, and the others take `--app <name>` or `EFN_APP` — and the generator rewrites it to the single `src/backend` + `src/frontend/web` entry of a generated project (`WriteAppsAsync`). Department, skill and convention patterns are written `^src/(?:[^/]+/)?backend/…` so the same pattern matches both layouts and ships unchanged; shipped skills and agents name the generated layout (`src/backend/...`).
- A template may carry `src/<template>/overlay/`, whose files replace the shared root files at the same path in a generated project (`ApplyOverlay`), and `ProjectTemplate` names the skills it leaves out and the embedded `CLAUDE.md`/`README.md` it is given.
- The tool resolves the template by **git tag matching its own version**. `publish-package.sh` enforces this: clean working tree → run tool tests → write the version into `EasyForNetTool.csproj` (the version's one source) → `dotnet pack` → commit `Bump version to $VERSION`, tag it `v$VERSION`, push branch and tag → `dotnet nuget push`.
- `CreateProjectGenerator` copies an explicit list of root files/directories (`.editorconfig`, `.gitignore`, `.gitattributes`, `global.json`, `package.json`, `agentic.config.json`, `docker-compose.yml`, `docker-compose.prod.yml`, `docker-compose.coolify.yml`, `.env.docker.example`, `.mcp.json`, `.envrc`, `docker`, `.config`, `.vscode`, `scripts`, `.claude` minus the `new-project` and `template-maintenance` skills, `memory/lessons` and the template's excluded skills, a `CLAUDE.md` and a `README.md` written from the template's embedded pair (`new-project-claude.md` / `new-project-readme.md` for multi-tenant, `user-facing-claude.md` / `user-facing-readme.md` for user-facing — an architecture change made in a template is written into its embedded `CLAUDE.md` too), and a root `.env` written from `.env.docker.example` with the project's names, fresh random secrets and development PostgreSQL/Redis ports — 5432/6379 unless something on the machine already holds them, then the next free ones, written into the connection strings too (`DevPorts`)), then lays out the task loop's `specs/` and `docs/` as an empty skeleton (`CopyTaskLoopSkeleton`; `.agent-queue/` and `.claude/memory/lessons/` appear when the loop first writes to them, and no `.gitkeep` is ever copied) — this repository's own specs, build records, queue and lessons never ship — and finally makes the project a git repository with one commit (a missing git or a refused commit is reported, never fatal). If a new root-level file should reach generated projects, it must be added to that list. Inside `.claude` the rule inverts: exclusion is by directory *name* at any depth, so anything added under `.claude` ships with no generator change. Markdown under `.claude` is rewritten on copy (`Backend.` → the new root namespace, `EasyForNet.slnx` → `<Name>.slnx`), so keep namespace references there in that qualified form; any other file type is copied byte-for-byte.
- Migrations are deliberately **not** copied into generated projects (`CopyDirectory(..., ["Migrations"])`); new projects run `dotnet ef migrations add Initial` themselves.

## Commands

Backend (from the repository root):

```sh
dotnet tool restore                 # restores dotnet-ef 10 pinned in .config/dotnet-tools.json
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
pnpm deploy:vps --host <ip> --domain <domain> --email <email>         # deploy to a VPS through Coolify: the platform at app.<domain> (--platform-subdomain <label> for <label>.<domain>), every tenant at <tenant>.<domain> (DNS: A for the platform host and A *.<domain>; --dns-provider/--dns-token for a DNS-01 wildcard certificate); a single-domain project (a user-facing one, whose docker-compose.coolify.yml names no TENANT_URL_TEMPLATE) is served at <domain> itself instead, with --www adding www.<domain> as a redirect (DNS: A for the domain, and for www) (scripts/deploy-vps.mjs + scripts/deploy/vps/remote.sh, docker-compose.coolify.yml)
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
./publish-package.sh                # interactive: version prompt + NuGet publish confirmation
```

Everything at once, from the repository root (the gate needs PostgreSQL running; the live check also needs Redis):

```sh
pnpm gate                           # build, backend + tool tests, web lint/tsc/vitest, engine + hook tests, next build
pnpm gate --fast                    # the same without the production web build
pnpm gate --changed --plan          # which steps the working tree's changes reach, without running them
pnpm verify --autostart             # the gate steps the diff reaches, plus the live API smoke check when an API's Source changed
pnpm verify --full                  # the same with every gate step
```

`verify` runs `gate.mjs --changed`: each gate step names the paths that can break it, only the steps a changed path reaches run, a documentation-only diff runs none, and a changed path no step watches (and `INERT` in `gate.mjs` does not name) runs them all. A new file type or top-level directory that a suite reads belongs in that step's `watches`.

The API that `verify` starts for the live check waits on `scripts/pg-ready.mjs` and `scripts/redis-ready.mjs` (a TCP probe of `ConnectionStrings:Redis`), both listed under `verify.service.dependsOn` in `agentic.config.json`. It never reuses a stale API: every script that starts one records it in `.agent-runs/api-<port>.json` with its pid and a fingerprint of the backend source it serves (`scripts/lib/api-freshness.mjs`), and before adopting an API already running on its port, `verify` asks `scripts/api-fresh.mjs` (`verify.service.freshness`) — one the source has moved past is stopped and replaced on the same port, and one with no record is never adopted. `pnpm stack up` checks its recorded stack the same way before reusing it.

## GitHub account

Each developer chooses the account `gh` acts as in their clone with `git config agentic.githubAccount <login>` (never committed; `--global` or an `includeIf` block works too), falling back to the shared `project.githubAccount` in `agentic.config.json` (`null` here) and, with neither, to whatever account `gh auth switch` made active globally. The chosen account's token, read from the OS keyring by `gh auth token --user` (`scripts/gh-token.mjs`, `scripts/lib/gh-account.mjs`), is exported as `GH_TOKEN`. In Claude Code the SessionStart hook `.claude/hooks/gh-account.mjs` writes it to `$CLAUDE_ENV_FILE`, so every shell command of the session uses it (`pnpm pr`, `pnpm auto:ship` and `claude -p` runs included); when that account is not signed in to `gh` on the machine, `gh` stays on the global account and the session start says so. Terminal setup (direnv's `.envrc`, the PowerShell profile hook) is in `tool/EasyForNetTool/new-project-readme.md` (the README a generated project gets) under "GitHub account" — never switch the global account with `gh auth switch`.

## MCP servers

`.mcp.json` gives every session three MCP servers, enabled for the project by `enabledMcpjsonServers` in `.claude/settings.json`. Each one starts through a wrapper in `scripts/mcp/`. The connection-reading helpers are in `scripts/lib/mcp-connections.mjs`, and `scripts/tests/mcp-connections.test.mjs` holds the file to these rules. `.mcp.json` itself names no credential: at start-up, the PostgreSQL and Redis wrappers read the connection strings from the app's `appsettings.Development.json` (`EFN_APP` picks the app) and pass them in the server's environment, never in argv.

- **`postgres`**: Postgres MCP Pro in `restricted` mode, which means read-only transactions with a time limit. SQL sent through MCP is not seen by `guard-bash.mjs`, so this mode is the only thing refusing a write. Schema changes still go through EF migrations.
- **`redis`**: the official Redis MCP server. It has no read-only mode, so every tool that writes (`mcp__redis__set`, `…__delete`, `…__expire`, …) is in `permissions.deny`, since this Redis holds the API's sessions. An upgrade that adds a writing tool adds it there too.
- **`playwright`**: Microsoft's Playwright MCP, headless (`--headless`), with a fresh profile each session (`--isolated`) and its output in the git-ignored `.playwright-mcp/`. It reaches the app on the hosts below once `pnpm dev` runs. A browser check ends with `browser_close`, so the browser does not hold memory for the rest of the session; the next browser call starts a fresh one.

Each wrapper pins its server's version. The PostgreSQL and Redis servers need `uv` (`uvx`) on the PATH, and a wrapper that cannot start says why on stderr.

## Local sign-in (browser testing)

`DataSeeder` creates two accounts on first run. Locally (Development and Testing) both use the password `Admin#123`:

| Account | What it is | Sign in at | Password |
|---|---|---|---|
| `admin` | the platform account (`IsPlatform`, no membership) | `http://app.localhost:3000` | `Admin#123` |
| `tenantadmin` | the Default tenant's administrator | `http://default.localhost:3000` | `Admin#123` |

The password comes from the `Seed` section of the appsettings files (`PlatformAdminPassword`, `TenantAdminPassword`) and is applied only when an account is created. A generated project gets the same local password (`CreateProjectGenerator.LocalAdminPassword`) and the same table in its `CLAUDE.md`. Production seeds both accounts with the random `SEED_ADMIN_PASSWORD` from the root `.env` (written by the generator, or by `scripts/deploy/vps/remote.sh` when it is empty), and the API refuses to start on `Admin#123` outside Development/Testing.

## Spec-driven development

Work is described in `specs/` and built by an unattended loop. Saving a markdown file there is
starting development: the planner splits it into tasks in `.agent-queue/todo/` (with
`Depends-on:` ordering), and the runner builds them one at a time on the work branch — brief →
`claude -p` → `pnpm verify` → required reviews → commit. `specs/TEMPLATE.md` is a worked example;
`specs/README.md` says what makes a brief work; `docs/AGENTIC_WORKFLOW.md` is the whole mechanism.

```sh
pnpm queue add "<task>"             # queue one task directly
pnpm queue plan                     # turn new specs/*.md into tasks, without building
pnpm queue drain                    # build everything runnable, serially
pnpm queue                          # what is waiting, blocked, done or failed
pnpm auto "<task>"                  # build one task now, outside the queue
pnpm loop                           # preflight → observe → plan → drain → report
pnpm schedule install               # run the loop on a timer (Task Scheduler / launchd)
pnpm auto:status                    # every attempt, its turns, cost and why it failed
pnpm monitor                        # read-only web page: tasks by lane per spec, live stream of the run (127.0.0.1:4000)
pnpm lessons                        # what past runs recorded for future ones
pnpm owes                           # which reviews and skills the working tree's change owes (the runner's rule)
pnpm pr                             # the pull-request URL for the current branch
pnpm test:claude-contract           # check the installed Claude CLI still emits what the runner reads
```

- **`agentic.config.json` is the one project-specific file.** It names the conventions every brief
  repeats, the departments (which agent owns which paths), the skills a diff owes, the gate and live
  checks, the service verify starts, and the hook rules. `scripts/lib/project-config.mjs` reads it;
  the rest of `scripts/` is stack-agnostic, except `gate.mjs`, `serve-api.mjs`, `api-fresh.mjs`, `stack.mjs`, `stop-api.mjs`, `stop-app.mjs`,
  `pg-ready.mjs`, `redis-ready.mjs` and `smoke.mjs`, which are how this stack builds and runs.
- **Delegation is checked, not trusted.** The departments a change owes are derived from its finished
  diff and compared with the subagents actually seen in the run's stream: `ui-ux-reviewer` designs a
  screen first; `data-engineer`, `backend-engineer`, `frontend-engineer` build; `qa-engineer`,
  `security-reviewer` (when owned paths changed) and `code-reviewer` (unless the diff is markdown
  outside `.claude/` alone, `exceptWhenOnly`) review together, in one tier. A retry keeps the design and build
  delegations of the run's earlier attempts, since their work is still in the tree; a review counts
  only in the attempt it judged. The agents are in `.claude/agents/`.
- **A changed screen is looked at, in the browser.** `ui-ux-reviewer`'s review is `"browser": "required"`:
  when the diff owes it, the lead runs `pnpm stack up` just before that tier — the API, `next dev` and the dev
  proxy, detached on free ports — and runs `pnpm stack down` as soon as the tier has reported (the runner stops
  a stack the session left running). The session has one browser, so the UI reviewer goes first, on its own,
  and the rest of the tier (with `qa-engineer`, which may use the browser for a flow a person walks through)
  follows once it has reported; two delegations whose browser calls overlap are refused. The reviewer's last
  review must open the page, take a screenshot and close the browser, or say in its own words
  `BROWSER: NOT NEEDED — <reason>` when nothing renders differently — a waiver the lead named in a delegation
  or follow-up is refused. A failed `stack up` excuses a review read from code only after the runner has tried
  `stack up` itself and failed too. Screenshots land in `.playwright-mcp/<branch>/<spec>/<task>/` (`manual/`
  outside a run); the runner moves any saved at the repository root there, and the build record lists them.
- **Verification is paid once per tree.** Specialists run the tests for what they changed; the lead
  runs `pnpm verify` once, before the reviews (inside a run it starts the API itself); the runner
  verifies the finished tree itself — it never takes the session's word for a pass — and reuses its
  own pass while the tree is byte-for-byte unchanged. Before an attempt starts, the runner probes
  every service `cycle.preflight` and `verify.service.dependsOn` name and exits 4 without
  spending anything (the drain puts the task back in `todo/`) when one is down and cannot be
  started; `--no-preflight` skips that.
- **Solo or team** is `project.workflow`. `solo` (the default) builds on whatever branch is checked
  out, the base branch included. `team` never plans or builds on the base branch — `queue plan`/`drain`,
  `loop`, `auto` and `schedule install` refuse there — so each spec is written, planned and built on a
  branch of its own and reaches the base through a pull request. `specs/`, `.agent-queue/todo/` and
  `.agent-queue/planned/` are tracked (planning commits them as `Plan <spec>`); `doing/`, `done/` and `failed/`
  are per machine and gitignored. A task has landed when a commit reachable from HEAD names it on a
  `Task:` line, which survives a rebase or squash merge. Each spec's tasks live in a folder named for
  the spec (`adhoc` for hand-queued tasks) and a task's identity is `<spec>/<name>`, so every spec
  numbers from `01-`; planning an edited spec again numbers on past the names it already used, and a
  planning call that writes outside its folder or reuses a name queues nothing.
- **The work branch** is `project.branch`, or whichever branch is checked out when that is `null`.
  The runner refuses a dirty tree that is not its own salvage (`--salvage` takes it over), a live
  drain and a half-finished git operation, commits each task with a `Task: <brief>` trailer, and
  **never pushes unless `AGENT_AUTO_PUSH=1`** — and nothing here merges. Pull requests go to
  `project.baseBranch` (else `origin/HEAD`); `pnpm pr` prints the URL, and
  `pnpm auto:ship "<subject>" --push` pushes a non-protected branch and opens one with `gh`.
  In `team`, a drain builds only the briefs its own branch added, and the guard refuses a commit
  on the base branch.
- **Spend is bounded** by `AGENT_MAX_USD_PER_TASK` (default 50), `AGENT_MAX_USD_PER_DRAIN` (200) and
  `AGENT_MAX_RUNS_PER_TASK` (3). Each attempt is also stopped by the CLI itself at `budget.maxTurns`
  parent turns (`--max-turns`) and at what is left of the task's ceiling (`--max-budget-usd`), and
  after `AGENT_MAX_MINUTES_PER_ATTEMPT` (120) of wall clock; no attempt starts once the task has run
  `AGENT_MAX_MINUTES_PER_TASK` (240). A stopped session is killed with everything below it, and the
  runner stops waiting on pipes an orphan still holds. A session whose stream has finished — a final
  `result`, nothing pending in the background — but whose CLI does not exit is closed after
  `budget.settleSeconds` (60, `AGENT_SETTLE_SECONDS`) of quiet and judged as finished, not timed out.
- **A task is verified on its own change.** The runner and the brief run verify with
  `--scope working` — what is committed on the branch was verified when it was committed — while
  `/verify`, `/ship` and a pull request still judge the whole branch. Inside a run, the lead's plain
  `pnpm verify` is answered by the runner (`AGENT_VERIFY_URL`, a loopback endpoint), which runs
  it itself and reuses that pass after the session when the tree has not changed, so the same gate
  is not run twice; `pnpm auto:status` shows each run's verify time.
- **Every session runs on `opus`**, the alias for the newest Opus: the runner and the planner
  through `budget.model` (overridden by `AGENT_MODEL`; `inherit` passes no `--model`), and every
  agent in `.claude/agents/` through its `model:` line.
- **The CLI's output is a contract.** Everything the runner decides — cost, turns, delegations,
  skills, limit stops, account refusals — is parsed from `claude -p --output-format stream-json`
  in `scripts/lib/claude-events.mjs`, and nowhere else. `scripts/tests/claude-stream-contract.test.mjs`
  replays streams captured from real CLI versions (`scripts/tests/fixtures/claude-stream/<version>/`).
  `pnpm loop` runs `pnpm test:claude-contract` once per new CLI version and builds nothing
  when it fails; after fixing the adapter, `pnpm test:claude-contract --record` captures the
  new version's fixtures.
- **Guards run in every permission mode.** `.claude/hooks/` refuses reading or writing `.env*` and the
  per-environment `appsettings.*.json`, edits to build output, `dotnet ef database drop`, destructive
  SQL, `git reset --hard` and its equivalents (`checkout -- .`, `restore .`, `stash clear`,
  `branch -D`), `git add -A`, force-pushes, pushes to a protected branch (and, in `team`, a commit
  on the base branch), every merge route and the VPS deploy (`pnpm deploy:vps`, through `hooks.deniedCommands`) — for the Bash and PowerShell tools alike, with git's global options (`git -C …`) seen
  through — and reading the secret files through the Read and Grep tools. `pnpm test:hooks`
  holds a block case and a neighbouring allow case for each rule; add both when you add a rule.
- **Records.** `.agent-runs/` (git-ignored) is every attempt, with its raw stream beside its log
  (`<run>-attempt-N.stream.jsonl`); each task's commit is its code, its brief leaving `todo/` and its
  build record — `docs/builds/<date-time>-<spec>/<task>.md`, one directory per planning of a spec, stamped with when
  planning started (`docs/builds/adhoc/` for a task queued by hand), written just before the commit;
  `.claude/memory/lessons/` is what runs learned, injected into later briefs; a lesson names
  no task, since the task that taught it means nothing to the unrelated ones that read it.

## Backend architecture

**Vertical slices under `Features/`.** Each feature is `Features/<Feature>/{Core,Endpoints}`:

- `Core` holds entities (`Core/Entities`, EF configuration in `Core/Entities/Configuration`), services, settings, and the feature's `IPermissionDefinitionProvider`.
- `Endpoints/<Area>` holds one file per endpoint plus an `<Area>Group.cs` that owns the route prefix.
- `<Feature>Feature.cs` implements `IFeature.AddServices`. `Helper.AddFeatures` reflects over the assembly at startup and calls it — features are never registered by hand in `Program.cs`.

**One endpoint = one file.** `UserCreateEndpoint.cs` is the canonical shape: the `sealed class ...Endpoint : Endpoint<TReq, TRes>`, its `...Request`, a FluentValidation `...Validator : Validator<TReq>`, the `...Response`/DTOs, and the Riok.Mapperly `[Mapper] partial class ...Mapper` all live together. Types are internal where possible; `Meta.cs` grants `InternalsVisibleTo("Backend.Tests")` so tests can reference them.

**Global usings live in `Meta.cs`** (FastEndpoints, FluentValidation, Mapperly, EF Core, `Backend.ShareData`, `Backend.Base.Dto`, `Backend.Permissions`, …). Do not re-add those per file; add new project-wide ones there.

**Feature isolation is enforced by tests.** `Tests/Architect/FeatureDependencyTests` fails if a type under `Backend.Features.X` depends on a type under `Backend.Features.Y` unless that type is marked `[AllowOutside]`. `[NoDirectUse]` (with `[BypassNoDirectUse]` as the escape hatch) enforces consuming a class through its interface. `Tests/Architect/Features/Feature{A,B}` are fixtures that exercise the rules themselves — not real features.

**Permissions** are string constants in `Permissions/Allow.cs`, declared as a hierarchy by each feature's `IPermissionDefinitionProvider`, enforced on endpoints via `Permissions(Allow.X)`, and reconciled into the database by `ShareData/DataSeeder` on every startup (adds/renames/deletes rows and strips deleted permissions from roles). Adding a permission means: constant in `Allow.cs` → definition in the provider → mirror the constant in the web app's `allow.ts`. A definition may also call `.RequireFeatures(...)` — see **Features (entitlements)** below.

Each definition also carries a `PermissionScope` — `Tenant` (the default), `Platform` or `Both` — and `SessionGrants` narrows the permissions a session is created with to the scope it acts in: `Platform` + `Both` acting in no tenant, `Tenant` + `Both` acting inside one, nothing at all for an ordinary account with no tenant. Which roles count follows the scope too: inside a tenant only that tenant's own roles, in no tenant only the platform roles (`Role.TenantId == null`) — so a platform role holds only `Platform` + `Both` permissions (`ChangePermissionsEndpoint` refuses a `Tenant` one with `tenantPermissionNotGrantable`, as it refuses a `Platform` one on a tenant role). **Permissions are the only authorization input**, so a tenant-scoped operation is kept out of platform scope by declaring a `Tenant`-scoped permission and by nothing else — there is no endpoint attribute beside it. The separate `User.IsPlatform` column names the account's tier, travels as the `is_platform` claim, and is read only where the tier itself is the question — sign-in, the Hangfire dashboard, leaving a tenant for platform scope, what tier a newly created account gets, and who a tenant administers. It is no standing inside a tenant: a platform account enters only a tenant it is a member of, and acts there on the roles that membership holds. Nor is it administered from inside one: `IUserService.TenantUsers()`, the tenant member endpoints and the role user counts leave platform accounts out unless the caller is a platform account acting in no tenant, so a tenant's administrators can neither see, add, re-role, remove, edit nor delete one.

**Features (entitlements)** answer a different question from permissions: not *may this caller do it*
but *does this tenant's plan include it at all* — the same answer for everyone in the tenant, its
administrator included. Entitlements are a fact about a tenant, so the whole system lives inside the
tenancy slice, in `Features/Tenancy/Core/FeatureManagement/`. The vocabulary other slices declare
their features in - and the services they ask questions of - is published with `[AllowOutside]`, the
same way `ITenantContext` is; everything that resolves or stores a value stays private to the slice.
Each slice declares its own features in `Core/<X>FeaturesProvider.cs`, beside the
`<X>PermissionsProvider` it already has; `<X>Feature.cs : IFeature` remains the slice's DI module and
has nothing to do with this. Adding a feature means: constant in
`Features/Tenancy/Core/FeatureManagement/FeatureNames.cs` → definition in the slice's provider →
mirror the constant in the web app's `feature-names.ts`. **Every feature ships
enabled by default**, so an installation that has sold nothing behaves as though the system were not
there.

A feature's value is resolved for one **target** through a chain, first answer winning: the tenant's
own override → what its `Edition` (plan) grants → the deployment's `FeatureManagement` configuration
section → the value the definition declares. `Edition` and `Tenant.EditionId` live in the tenancy
slice; the stored values are `FeatureValue` rows keyed by `(ProviderName, ProviderKey)` rather than by
a tenant column, which is what lets them be read while a session is created and no tenant scope exists.
A child feature is not in force whenever an ancestor toggle is off. `IFeatureValueResolver` takes the
target as an argument and never reads ambient state; `IFeatureChecker` is the thin convenience over it
for endpoint code, which fills the target in from `ITenantContext` and refuses loudly when no scope has
been established.

**A permission may declare `.RequireFeatures(...)`**, on a leaf or on a group node, in which case every
permission beneath it inherits the requirement. `IPermissionFeatureFilter` is the only place that rule
is written, and its two callers must not be allowed to disagree: `SessionGrants` (the permissions a
session is created with) and `GetDefinePermissionsEndpoint` (the catalogue a role is edited from).
`GetInfoEndpoint` (what the web app gates on) agrees with the first by construction, because it reports
the session's own roles and permissions rather than recomputing them. Plan gating is
**computed when the session is created, and the session is revoked when the plan changes**: changing a
tenant's edition or its feature values ends every session in that tenant, and changing an edition's
feature values or deleting it ends every session in every tenant on it (see **Auth**), so the tenant's
users come back under the new plan when they next sign in. A change to the `FeatureManagement`
configuration section revokes nothing and reaches a session only when it is next replaced;
`IFeatureChecker` calls read the current value on every call. Platform scope narrows nothing: an account acting in no tenant is
inside no plan, and gating the permissions that administer the feature system would make a feature
switched off impossible to switch back on. Two architecture tests hold the line — no `Platform`-scoped
permission may require a feature, and every feature a permission names must actually be declared.

Two consequences worth keeping in mind. Gating never removes a grant: `DataSeeder` still persists a
row for every permission and still grants the platform and bootstrap-tenant administrator roles their
whole scope (other tenants' administrator roles get theirs from
`ProvisionTenantAdministratorRoleAsync` when the tenant is created or gains its first member), so
turning a feature back on restores the permission with nothing to re-grant — and `ChangePermissionsEndpoint`
carries plan-hidden grants through a replacement rather than reading the form's silence about them as
a removal. And an endpoint gated on a feature alone, with no permission to hang it on, calls
`featureChecker.CheckEnabledAsync(...)` in its handler rather than declaring an attribute, so
"permissions are the only authorization input" stays true: entitlement is a business precondition, and
it answers 403 `featureDisabled` through `ExceptionProcessor`.

A numeric feature is a **limit**, and exceeding one throws `FeatureLimitExceededException`, which
`ExceptionProcessor` answers with 403 `featureLimitExceeded`. Two are enforced. `Identity.MaxUserCount`
is checked in `TenantMembershipService` under the tenant row lock, so concurrent additions cannot both
take the last seat: `AddAsync` checks it for every membership, and `UserCreateEndpoint` calls
`ReserveSeatAsync` inside the same transaction as the account it creates. `GetSeatsAsync` is the one
reading of seats taken and seats allowed; platform accounts take none. The guard enforces it, and
`GET /users/seats` (the acting tenant) and `GET /tenants/{tenantId}/members/seats` (the route tenant)
report it, so the web app disables its create and add-member buttons exactly when the API would refuse. `FileUploadEndpoint` holds every upload
made inside a tenant, account-owned ones included, to `FileManagement.Enabled` and
`FileManagement.MaxFileSizeMb`; an upload in platform scope answers to `Payload:MaximumSize` alone.
On the web, `FileUpload` and `MultiFileUpload` apply the stricter of their `maxSizeBytes` and
`usePlanMaxUploadBytes()`.

**Settings** answer a third question: not *may this caller do it*, nor *does the plan include it*, but
*how does it behave here* — a typed value the platform and each tenant may override at run time. The
system is the `Settings` slice (`Features/Settings`); what other slices use — `ISettingDefinitionProvider`,
`SettingDefinitionContext`, `SettingDefinitionBuilder<T>`, `SecretSettingAttribute`, `PlatformSettingAttribute` and `ISettingProvider`
— is published with `[AllowOutside]`, and everything that resolves or stores a value stays private to it.
A setting is a plain class whose read-write properties are its values and whose initializers are its
code default, with a FluentValidation validator beside it; each slice registers its settings in
`Core/<X>SettingsProvider.cs` (`context.Add<T>(name, validator)`), beside its permission and features
providers, discovered by reflection. Chaining `.FromConfiguration("Section")` makes that configuration
section, bound onto `new T()` once at startup, the default whenever the deployment supplies it —
`EmailSettings` (`External/Email`, setting `Email`) is defaulted from the `EmailSettings` section this way.
A value resolves **property by property**, first answer winning: the tenant's own override → the
platform's (`TenantId == null`) → the default; the overrides are `SettingValue` rows (`IMayHaveTenant`)
holding only the properties that scope set. A duplicate name, a class registered twice, an unbindable
section or a default its own validator rejects stops startup. A `[SecretSetting]` property is a string
stored encrypted with ASP.NET Data Protection, never returned by the API (only `isSet`), and — when it
names the properties it is bound to — resolves to `""` wherever a higher layer overrides one of them
without supplying its own, so a tenant that repoints a server does not inherit the platform's password. A `[PlatformSetting]` property is
the platform's alone: resolution skips the tenant layer for it (its source is never `tenant`, and a tenant row
holding it has no effect), `PUT /settings/{name}` refuses it inside a tenant with 400 `settingPropertyPlatformOnly`,
`GET /settings` marks it `isPlatformOnly`, and startup refuses one that is also `[SecretSetting]`.
A resolved setting carries its secrets in plaintext, so it is never returned from another endpoint,
logged, put in an exception message, or passed as a job argument; a setting naming where the server connects must be validated against
internal addresses, because every tenant administrator chooses it.
Code reads a setting through `ISettingProvider.GetAsync<T>()` for the acting scope, or
`GetAsync<T>(tenantId)` for an explicit target (`null` meaning the platform) — the form a Hangfire job
must use, and an anonymous endpoint too, which names the platform for account-level work or the tenant
being entered once its membership is checked, never the caller's ambient scope. `GET /settings`, `PUT /settings/{name}`
and `DELETE /settings/{name}` list every declared setting with each property's source and replace or
remove the acting scope's own overrides, under `Settings.View` / `Settings.Update` (`PermissionScope.Both`,
gated on no feature); `app/[lang]/(app)/settings` edits them, one tab per setting it knows (small cross-cutting options share the `General` setting, `GeneralSettings`). A settings
change revokes no session: what sign-in or refresh decides from one (as `GeneralSettings` does) reaches a
session when it is next replaced. Test classes that write a platform row share the `Settings` collection
through `SettingsTestsBase`, which removes every platform row after each test.

**Localization.** Translations are served by the API, not bundled with the web app. The shipped strings are nested JSON files in `Features/Localization/Core/Resources/<code>.json`, embedded in the assembly and flattened to dotted keys (`common.save`) once by `LocalizationResourceStore`; `LanguageCatalog` holds each code's display name and `isRtl`. In Development, when that folder is beside the content root, `DiskLocalizationResourceStore` reads the files from it instead and reloads them on save (debounced, swapping in a whole new snapshot; `LocalizationResourceParser` is the parsing both stores share): a translation edit is served without a rebuild or restart, a save that breaks a file keeps the last good set and logs the file, and the set of cultures stays the one the API started with, so a new language file needs a restart. The csproj marks the files `Watch="false"`, so `dotnet watch` does not restart the API for them. Production and Testing read the embedded files as before. The disk store also carries a content `Version` (SHA-256 over the snapshot, stable across restarts) that changes only when a reload changes what is served, and anonymous `GET /localization/resources/changes` streams it as server-sent events (`event: version`) on connect, after each such reload and every 20 s as a heartbeat; every caller gets the same answer, it ends with the request or the host's shutdown, it is not in the OpenAPI document, and it answers 404 wherever the disk store is not in use, so Production and the test host never serve it (`ResourceChangesEndpoint`, `LocalizationChangeStream`). On top of them sit two tenant-optional (`IMayHaveTenant`, `TenantId == null` meaning the platform) tables: `LocalizationText` overrides one key in one culture, and `LanguageSetting` holds a scope's enabled cultures and default. A text resolves first answer wins: the acting tenant's override → the platform's → the shipped value for the culture → the shipped English value. Languages resolve per row, not per key: the tenant's own `LanguageSetting` row → the platform's → every shipped culture enabled with no default. The culture served is the one requested if enabled, else the scope's default, else `en`, else the first enabled. The `/localization` endpoints go through `ILocalizationService`, feature-internal like every other slice service: `GET resources/{culture}` is anonymous (a signed-in caller sees the tenant it acts in, or the platform's overrides only in no tenant; an anonymous caller on a tenant host sees that tenant's texts and language settings, named to `ILocalizationService.ResolveResourcesForAsync` explicitly with no tenant scope opened, and anywhere else — the platform host, an unknown tenant's host, `None` — the platform's only), and `GET/PUT/DELETE texts` and `GET/PUT/DELETE languages` edit the acting scope's own overrides under `Localization.View` / `Localization.Update`, both `PermissionScope.Both` and gated on no feature. `Tests/Features/Localization/Core/LocalizationResourceStoreTests` keeps every shipped file on English's exact key set, with no empty value, no value equal to its key, and a `LanguageCatalog` entry per file. The same resolution chain, through the narrow `[AllowOutside]` `IErrorMessageLocalizer` (`ErrorMessageLocalizer` is a thin wrapper over `ILocalizationService`, so the global error plumbing outside the feature never depends on the full service), is what puts a coded API error's message into the request's own culture — see Errors below.

**Data access.** `AppDbContext` applies entity configurations from the assembly, installs a global soft-delete query filter for `ISoftDelete`, and fills audit/normalized properties on save. List endpoints take a `ListRequestDto<TId>` and call `IQueryableExtension.Process(request)` for sorting/paging; sortable fields must be whitelisted in the request validator. A read-only query is `AsNoTracking()` and projects with `Select` to the columns it uses rather than loading entities with `Include`; every `Skip`/`Take` follows an `OrderBy` ending on a unique column (`Process` adds `Id` as tie-breaker), and in Development/Testing an unordered row limit throws (`RowLimitingOperationWithoutOrderByWarning`, configured in `Program.cs`).

**Auth.** A `Jwt_Or_Cookie` policy scheme picks JWT bearer when an `Authorization: Bearer` header is present, cookies otherwise. **A token or auth cookie carries only who the caller is (`ClaimTypes.NameIdentifier`) and which session (`sid`)**; everything else — username, email, tier, acting tenant, roles, permissions — is a `SessionRecord` in `ISessionStore` (`Features/Identity/Core/Sessions`). The store is Redis (`ConnectionStrings:Redis`, every key prefixed with `Redis:InstanceName`) in every environment but `Testing`, where one in-memory store is shared by the whole run so the tests need only PostgreSQL. Sign-in, refresh and tenant switch/exit go through `ISessionIssuer`, which computes the session with `SessionGrants` and writes it to the store for `Auth:RefreshTokenValidity`; refresh and switch/exit delete the session they replace.

**The notification hub** (`/hubs/notifications`, `Features/Notifications/Core/Push`) is behind the same authentication and session validation: its upgrade request answers 401 exactly when an HTTP request with the same credential would, and 503 `sessionStoreUnavailable` when the store is down. A browser authenticates it with the auth cookie; a bearer client passes `?access_token=`, which the policy scheme and the bearer handler honour on the hub's path alone (anywhere else the parameter is ignored), and which is kept out of the logs by pinning `Microsoft.AspNetCore.Hosting.Diagnostics` to `Warning` in `Program.cs`. An upgrade whose `Origin` is neither the request's own origin (its scheme and host) nor one of the `Web` domains (the list the CORS policy allows) is refused with 403 by `NotificationHubOriginMiddleware`, so another host on the same site cannot open the hub with a visitor's cookie; one with no `Origin` (a non-browser client) is let through. The upgrade is also bound to its host by `TenantHostSessionMiddleware`, like any other request. It is server-to-client only and WebSockets only; see the `notifications` skill.

**Every authenticated request reads its session.** `SessionAuthentication` chains `SessionPrincipalValidator` onto both handlers' events, so it runs after the token or cookie authenticates and before authorization. It loads the session `sid` names: one that is missing, expired or belongs to another account than `NameIdentifier` fails authentication and answers 401; one that stands is projected by `SessionClaims.Project` onto the request's in-memory principal as the role, `permission`, `tenant_id`, `tenant_identifier`, `is_platform`, name and email claims the rest of the API reads. That projection is the only place a session becomes claims, so `Permissions(...)`, `ICurrentUserService`, `TenantContextProcessor` (which establishes the tenant from `tenant_id` alone, with no database read) and `GetInfoEndpoint` all see the stored session, never the token. A store that cannot be reached fails closed: `SessionStoreUnavailableMiddleware`, straight after `UseAuthentication()`, answers **503 `sessionStoreUnavailable`** — never 401, and never an anonymous pass. Sign-out deletes the caller's session as well as its refresh tokens, so the access token it signed out with answers 401 at once.

**The host chooses, it never grants.** `ITenantHostResolver` (`[AllowOutside]`, `Features/Tenancy/Core/Hosting`) reads `Request.Host` against `Web:DefaultDomain`, the platform origin (`http://app.localhost:3000` in development), and `Web:TenantOriginTemplate`, whose first host label is `{tenant}` (`http://{tenant}.localhost:3000`): pure parsing, no database read, answering `Platform`, `Tenant(identifier)` (one label, compared case-insensitively) or `None` — an unknown host, or any host at all when the template is empty, which is how the `Testing` host and bearer clients on unknown hosts run. It also builds `TenantUrl(identifier)` (null under an empty template) and `PlatformUrl()`, resolves a host handed in as text (`ResolveHost`), and names `RequestOrigin(context)` — the tenant's origin on a tenant host, else the platform origin — which every emailed link is built from, so the password-reset and re-sent verification links point at the host the request came from, never at a signed-in caller's tenant. Anonymous `GET /tenants/host` tells the web app what its host names (`platform` — every host while the template is empty, `tenant` with name, identifier and status, or `unknown` for a host that is neither the platform's nor a tenant's while it is set, which the web app shows as naming no tenant — each plus `platformUrl`, the `tenantUrlTemplate` — null under an empty template — and `isSignupEnabled`, the platform's `General.IsSignupEnabled`; 404 `tenantNotFound` for an unknown or deleted tenant), anonymous `GET /tenants/tls-allowed?domain=` answers 200 only for the platform host or an existing tenant's (for a proxy issuing certificates on demand; 404 for everything while resolution is off), and `GET /account/get-info` reports each tenant's `url` and the `platformUrl`. The session stays the only authority: each `SessionRecord` carries its tenant's `TenantIdentifier`, projected as the `tenant_identifier` claim, and `TenantHostSessionMiddleware`, straight after `SessionStoreUnavailableMiddleware`, refuses an authenticated request — an endpoint or the hub upgrade — with **403 `tenantHostMismatch`** when on a tenant host its `tenant_identifier` is not the host's, or on the platform host its session acts in a tenant; `None` skips the check. It compares the projected claims and reads nothing else, so a store outage still answers 503 before it. Behind a proxy, `X-Forwarded-Host` is honoured (`ForwardedHeaders.XForwardedHost`) from the same proxies as the other forwarded headers.

**An access change revokes the affected sessions at once**, through the `[AllowOutside]` `ISessionRevocationService` — the only way another slice ends a session; nothing outside Identity touches `ISessionStore`. It runs after the change commits (it refuses to run inside an open transaction, so a rolled-back change revokes nothing) and deletes the `AuthToken` refresh rows before the store records, so the old access token answers 401 on its next request and its refresh token is refused:

| Change | Sessions ended |
|---|---|
| A user deactivated or deleted, or their password reset | every session of that user |
| A caller changing their own password | every session of that user but the current one |
| A user's roles changed (`UserUpdateEndpoint`) | that user's sessions in the scope acted in |
| A role's permissions replaced, or the role deleted | its holders' sessions in the role's scope |
| A member removed from a tenant, or their tenant roles replaced | that user's sessions in that tenant |
| A tenant suspended or deleted, its edition changed, or its feature values changed | every session in that tenant |
| A tenant's identifier changed (`TenantUpdateEndpoint`; an unchanged identifier revokes nothing) | every session in that tenant |
| An edition's feature values changed, or the edition deleted | every session in every tenant on it |

**An ended session also closes its hub connections.** Every deletion of a session record — each row above, sign-out, and the session replaced by refresh or by tenant switch/exit — goes through the `ISessionStore` that `PublishingSessionStore` wraps, which, once the store has deleted it, announces the ended `sid`s to every `[AllowOutside]` `ISessionEndedHandler` on every API instance: over Redis pub/sub on `ConnectionStrings:Redis` (channel prefixed with `Redis:InstanceName`) outside `Testing`, in process under it. Notifications' handler aborts every hub connection that `sid` authenticated. An announcement that fails is logged and never fails the sign-out, refresh, switch or revocation that made it.

A new endpoint that changes what a session may do — an account's activity, credentials or roles, a role's permissions, a membership, or a tenant's status or plan — must revoke the same way (profile fields such as username and email do not revoke; a session keeps the values it was created with until it is replaced), and a new point that issues a session must go through `ISessionIssuer` and call `TokenService.RecordSessionTenant` and `TokenService.RecordSessionId` with the `SecurityStamp` it was authorized under. Revocation is not atomic with the change: a store outage part-way through answers 503 with the change committed and the refresh rows gone, but the store records still standing, so the old access token works again once the store is back, until `Auth:AccessTokenValidity` runs out — a 503 there does not mean the change was not applied. What revokes nothing — `DataSeeder`'s startup reconciliation, the `FeatureManagement` configuration section — reaches a session when it is next replaced. Refresh still re-examines the account: `TokenService.SetRenewalPrivilegesAsync` refuses a deactivated account and a refresh token issued before the account's `SecurityStamp` last changed, and drops a tenant that has been suspended, deleted or left, renewing the session without one rather than ending it. `Auth:AccessTokenValidity` bounds the access token and the auth cookie alike — the cookie is configured with `SlidingExpiration = false` so a browser goes through that refresh on the same clock as a bearer client. Sign-up creates a tenant, so it is open only while the platform's `General.IsSignupEnabled` (a `[PlatformSetting]`, off by default) is on — refused otherwise with 403 `signupDisabled` before anything is looked up, and reported to the web app as `isSignupEnabled` by `GET /tenants/host` — and it answers only on the platform host or under `None` and refuses a tenant host with 400 `tenantHostMismatch`; its verification email links to the new tenant's origin (`Web:DefaultDomain` under an empty template). A tenant identifier is its host's first label, so `TenantValidationRules.TenantIdentifier(...)` — the one rule sign-up, tenant create and tenant update share — refuses `app`, `www`, `api`, `admin`, `mail`, `smtp`, `static`, `cdn`, `status`, `help`, `docs`, `hangfire` and the platform host's own first label with `tenantIdentifierReserved`. Sign-in picks the tenant from the host first. On a tenant host the tenant is the host's, for platform accounts too, through the same `tenantNotFound` / `notTenantMember` / `tenantSuspended` checks, and a `TenantIdentifier` naming another tenant is refused with `tenantHostMismatch`; on the platform host a platform account signs in with no tenant (naming one is `tenantHostMismatch`) and an ordinary account is refused with `tenantHostRequired`. Under `None`, sign-in puts an ordinary account into exactly one tenant — its single active membership, or the `TenantIdentifier` it supplies — and refuses with `tenantRequired` otherwise; a platform account signs in with no tenant unless it names one. `POST /tenants/switch` and `POST /tenants/exit` answer 403 `tenantHostMismatch` on a resolved host — there, changing tenant is navigating to another host and signing in — and work as before under `None`, which is what bearer clients use. Every tenant a session enters — at sign-in, on `POST /tenants/switch` and at refresh — needs a live membership of it, whatever the account's tier; a platform account returns to platform scope through `POST /tenants/exit`. Refresh tokens, forgot-password tokens and notifications past `Notifications:RetentionDays` are cleaned by Hangfire recurring jobs registered at the end of `Program.cs`.

**Errors.** Endpoints call `this.ThrowError(ErrorCodes.X)`, naming only the code — never an English message, which would drift from what `error.server.<code>` ships and would have to be kept in step across every resource file by hand. `ErrorCodes` members (`ErrorHandling/ErrorCodes.cs`) are `public static readonly ErrorCode` values, `ErrorCode` (`ErrorHandling/ErrorCode.cs`) a `readonly record struct` wrapping the code string with deliberately no implicit conversion to `string` — read `.Value` where a plain string is actually required (a `switch` case, an attribute argument, `WithErrorCode(ErrorCodes.X.Value)`). The coded overloads are extensions on `EndpointExtension`, called through the `this.` receiver: FastEndpoints' `Endpoint<TRequest,TResponse>` declares its own `ThrowError` overloads, none taking an `ErrorCode`, so `this.ThrowError(ErrorCodes.X)` binds the extension, while a bare `ThrowError(ErrorCodes.X)` never considers extensions and does not compile. The missing implicit conversion to `string` is what keeps it that way — with one, FastEndpoints' `ThrowError(string message, int? statusCode)` would become applicable and win, sending the code as the message. FastEndpoints serializes ProblemDetails with the error code included, and `ExceptionProcessor` / `ToLargePayloadProcessor` / `UnsupportedMediaTypeResponseProcessor` are wired globally in `Program.cs`. `Program.cs` also installs ASP.NET's request-localization middleware ahead of `UseFastEndpoints` — `Accept-Language` only, supported cultures the shipped resource files, default `en` — and a business error, one whose code carries an `error.server.<code>` resource key (a `ThrowError` call, a validator rule declared with `.WithErrorCode(ErrorCodes.X.Value)`, `featureDisabled`/`featureLimitExceeded`, payload-too-large, the DB-error mapping, and the generic 500 outside Development), is served in that culture through `ErrorLocalization.LocalizeErrorAsync`, an extension over the narrow `IErrorMessageLocalizer`: `LocalizingResponseSerializer` (installed as `Serializer.ResponseSerializer`; FastEndpoints 8 passes the response modifier `null`) calls it to rewrite a ProblemDetails response's `errors[].reason` (and `detail`, where it mirrors one error), while `ExceptionProcessor` and `ToLargePayloadProcessor` call it directly for the responses they build by hand. `TenantContextProcessor` is registered ahead of `ToLargePayloadProcessor` precisely so a 413 already has a resolved tenant scope to read overrides from; the permission refusal `AuthorizationRefusalResultHandler` answers with runs inside `UseAuthorization`, ahead of every FastEndpoints pre-processor, so for that one case `LocalizeErrorAsync` falls back to reading the session's own `tenant_id` claim the same way `TenantContextProcessor` does (`TenantContextProcessor.ReadSessionTenantId`), used for nothing but choosing which override text applies. A failure resolving the message (the database being unreachable, say) is logged and answered with the shipped English text for the code, read straight off the resource store with no database involved — or, for a code with no resource key (a plain FluentValidation rule), the message as written — rather than turning a classified error into an unrelated 500. A message's `${propertyName}` is filled with that field's own localized label — a `Normalized` suffix stripped, first letter lowercased — falling back to the raw field name when no such label is shipped. A plain FluentValidation rule with no `ErrorCodes` constant behind it (`NotEmptyValidator`, …) has no resource key and is left exactly as FluentValidation wrote it; FluentValidation's own per-culture default messages (its `LanguageManager`) are deliberately left enabled rather than disabled, so such a rule still varies by the ambient `CurrentUICulture` the request-localization middleware sets, independently of this mechanism.

**Startup guards** worth knowing before changing configuration: the JWT key placeholder and the local seed password `Admin#123` (`SeedSetting.LocalPassword`, in either `Seed` value) are rejected outside Development/Testing, a missing `ConnectionStrings:Redis` is rejected outside Testing (a Redis that is configured but down does not stop startup — requests answer 503 `sessionStoreUnavailable` until it is back), `Database:ApplyMigrationsOnStartup` defaults to true only in Development/Testing, `Web:TenantOriginTemplate`, when set, must hold exactly one `{tenant}`, as the whole first host label, and parse as an absolute URI once substituted (`Testing` forces it empty in `Program.cs`), and the `Payload`/`Web`/`Auth`/`Notifications`/`Seed` options are `ValidateOnStart` (`Seed:PlatformAdminPassword` and `Seed:TenantAdminPassword`, the passwords the seeded administrators are created with, must be 8 to 50 characters) (`Notifications:RetentionDays`, default 90, and `Notifications:MaxConnectionsPerUser`, default 20 hub connections per account per API instance, must both be greater than zero). Behind a reverse proxy in another container, `ForwardedHeaders:TrustAllProxies` makes the API honour its `X-Forwarded-*` headers (`For`, `Proto` and `Host`) (only loopback proxies are trusted otherwise), and `DataProtection:KeysPath` persists the Data Protection key ring — which encrypts `[SecretSetting]` values — to a directory that must outlive the container; `docker-compose.prod.yml` sets both. The notification hub scales out through a Redis backplane on `ConnectionStrings:Redis`, its channels prefixed with `Redis:InstanceName`. Under `Testing` the host additionally runs no Hangfire worker and no hub backplane (hub pushes stay in process), logs at `Warning` and applies no request rate limit — defaults that live in `Program.cs` because `appsettings.Testing.json` is not in source control.

## Backend tests

xUnit v3 + `FastEndpoints.Testing`. `App : AppFixture<Program>` runs the host with environment `Testing` and is registered as an **assembly fixture** in `Tests/Meta.cs`, so it is built, migrated and seeded once for the whole run. `AppTestsBase` gives each test its own `Client` and its own DI scope — `DbContext`, `TenantContext` and `Service<T>()` all resolve from it — plus `SetAuthTokenAsync()` (defaults to the default tenant's administrator `tenantadmin`, signing in with the `Seed:TenantAdminPassword` configuration value the seeder used, exposed as `TestUsers.AdminPassword`; `SetPlatformAdminAuthTokenAsync()` signs in as the platform administrator `admin`) and `CreateAdminUserAsync`. Tests call endpoints type-safely — `Client.POSTAsync<UserCreateEndpoint, UserCreateRequest, UserCreateResponse>(request)` — assert with FluentAssertions, and build payloads with Bogus `Faker<T>`. Shared fixtures live in `Tests/Seeder` (`TestRoles`, `TestUsers`, `TestsDataSeeder`); reuse them instead of creating ad-hoc roles. **Test classes run in parallel**, one collection per class, so a test must not depend on global database state it did not create; a class that shares a resource with another names a `[Collection]` for itself (`Notifications`, `FileManagement`, `BootstrapTenant`, `FeatureManagement`, `Localization`, `Settings`). The test host substitutes a cheap password hasher, a mail transport that sends nothing but records each message (`RecordingEmailTransport`), a test-only probe setting, a storage wrapper that records every saved file so the run can remove what its tests left (each test deletes its own uploads with `DeleteAfterTest`), and a wrapper over the in-memory session store that a test can make unreachable for sessions or accounts it created itself (`Tests/Fakes`); `SessionOfAsync(accessToken)` reads the session a token names, since the token holds nothing but `sid`. Under `Testing`, `Program.cs` also runs no Hangfire worker and no hub backplane, logs at `Warning` and lifts the request rate limit.

## Frontend architecture

Next.js App Router under `app/[lang]/` — **every route is locale-prefixed**. There are no public pages: the dashboard is the home page (`/`). Route groups: `(auth)` (signin/signup/profile/password flows) and `(app)` (the signed-in shell — sidebar and header — around the dashboard and every other screen, adding no URL segment, so screens live at `/users`, `/tenants`, `/settings`, …). Page components are server components that resolve `params`, fetch a title via `getServerTranslation(lang, key)`, and render an interactive client component from a sibling `_components/` folder inside `PageContent`.

`proxy.ts` (Next 16's renamed middleware) does two things: locale negotiation and auth gating — every page requires the auth cookie except the anonymous screens `anonymousUrls` in `auth-urls.ts` names (sign-in, sign-up, password recovery, email verification, ticket sign-in, `/unauthorized`); the `authUrls` registry beside it maps screens to the permissions they need. The routable locales are `i18n/config.ts`; the default locale is rewritten, the others redirected, and the locale decision itself is the pure `decideLocaleRouting` in `i18n/locale-routing.ts`. A URL with no locale gets one from `i18n/resolve-locale.ts` — the `preferred-language` cookie → the `scope-language` cookie → `Accept-Language` → the default — counting only cultures in the `scope-languages` cookie (the acting scope's enabled set), and a URL whose locale is routable but not enabled is redirected to the resolved one, so the proxy and the API always agree on the served culture.

**Translations come from the API** (see **Localization** above). `getDictionary` in `i18n/server.ts` is a `cache()`d server fetch of `GET /localization/resources/{culture}` that forwards the request's cookies, so tenant and platform overrides resolve for the caller; when the API cannot be reached it falls back to an empty dictionary. A missing key translates to `''`, so **every translator call carries its English default after `||`** — `t('common.save') || 'Save'`, `(await getServerTranslation(lang, 'brand.name')) || 'Easy For Net'`, a key known only at run time `|| humanizeKey(value)` — and that default is what renders when the API is down; `i18n/default-texts.test.ts` fails when a literal-key call has no default or a plain-string default differs from `en.json`. It loads `next/headers` lazily so the `@/i18n` barrel stays safe for client components. Import every translator from `@/i18n`, never from a subpath. In development (`NODE_ENV === 'development'`) the root layout also mounts `TranslationReloader` (`components/layouts/translation-reloader.tsx`, decisions in `i18n/translation-reload.ts`): it listens to that stream through the same-origin `/api` and calls `router.refresh()` when the version changes, so an open page re-renders with the new strings and keeps its client state; it reconnects after an error or a 404 (the API restarting) with a 1→30 s backoff, and closes its stream while the tab is hidden. The root layout hands the whole response — served `culture`, `defaultCulture`, enabled `languages`, flat `resources` (`i18n/translate.ts` looks keys up and interpolates `${name}`) — to `TranslationProvider`; the language dropdown lists those languages and RTL follows the served language's `isRtl`. `LocaleGuard` (`components/layouts/locale-guard.tsx`, decision in `i18n/locale-guard.ts`) navigates to the served culture when the URL's locale is not enabled, or to the scope's default when the visitor has no `preferred-language` cookie, only ever targets a culture that is enabled and routable, keeps the `scope-language` (default) and `scope-languages` (enabled set) cookies in step, and clears a `preferred-language` cookie naming a culture the scope does not enable. `i18n/locale-routing-loop.test.ts` replays proxy → API → guard hops over a matrix of scopes and visitors and fails if any combination does not settle. Sign-in calls `router.refresh()` so the layout re-fetches for the scope it entered; changing tenant is never done in place — it is navigating to that tenant's address (see below). Overrides and language settings are edited on `app/[lang]/(app)/localization`.

**Data layer is RTK Query.** `store/api/_app-api.ts` defines the single `appApi` with a `baseQueryWithReauth` that serializes refresh attempts through an `async-mutex` and signs the user out (redirecting to `/signin?redirect=…`) when refresh fails. Feature APIs live in `store/api/<feature>/<area>/{<area>-api.ts,<area>-dtos.ts}` and attach via `appApi.enhanceEndpoints({ addTagTypes: [...] }).injectEndpoints(...)` — never call `createApi` again. DTO types mirror the backend request/response classes by name.

**The browser reaches the API same-origin, at `/api`** on the web app's own host (`environment.apiUrl`; the development proxy and the production reverse proxy route `/api` and `/hubs` to the API), so the auth cookie is first-party and the API sees the visitor's host; the Next.js server's own fetches go through `serverApiFetch` (`lib/server/api-fetch.ts`) to `API_INTERNAL_URL`, forwarding the visitor's host as `X-Forwarded-Host`. **The host is the tenant.** Each host keeps its own session, so the web app never switches tenant in place and calls neither `/tenants/switch` nor `/tenants/exit` (`store/tenant-cache.test.ts` fails if it does): the sign-in page has no tenant field and names the tenant from `GET /tenants/host` (fetched on the server by `lib/server/host-tenant.ts`; the root layout renders `TenantNotFound`, linking to `platformUrl`, in place of every route on a host that names no tenant), and another tenant is a plain link — opening in a new tab, through `TenantLink` — to the `url` `GET /account/get-info` reports for each tenant, or to its `platformUrl`; `/select-tenant` lists them that way, and the user menu so links the platform. A tenant in the user menu and the tenants table's sign-in action instead open the tenant signed in (`useOpenTenant`): `POST /account/sign-in-ticket` issues a single-use, 60-second ticket (`ISignInTicketStore`, Redis beside the sessions, only its hash stored) on the standing a sign-in there needs, the hook opens `/ticket-signin` on the tenant's host in a new tab and hands it the ticket with `postMessage` — never in a URL — and that page accepts it only from its opener on one of the deployment's own origins (`isDeploymentOrigin` against `GET /tenants/host`, then `GET /tenants/tls-allowed` for the sender's host, so a reserved label such as `docs.` that may run someone else's script is refused) and redeems it through `POST /account/sign-in-ticket/redeem`, which refuses a browser request from any other origin with 403 before reading the ticket, and re-checks the account, its security stamp, its membership and the tenant and refuses any host but the ticket's tenant's. Keeping the ticket out of every URL is what stops a link from signing a visitor in to the sender's account, so never add a way to redeem one from the address. The UI, the code and its comments call a tenant a *tenant*, never a *workspace* (`store/tenant-cache.test.ts` fails on the word anywhere in the web app). Never build a tenant address from a domain written in the web app: the only other source is `tenantUrlTemplate` from `GET /tenants/host`, which sign-up uses to preview a new tenant's address and link to its sign-in page (`lib/utils/tenant-url.ts`). Sign-up is offered on the platform host; a tenant host links to the platform's.

Client permission checks use the `Allow` map in `allow.ts`, kept in sync with the backend constants. Shared pieces: `components/{custom,ui,layouts,notifications}`, `hooks/` (`use-table-url-state`, `use-localized-router`, `use-debounce`, `use-notification-hub` — one SignalR connection to the notification hub, polling the unread count only while it is down), `lib/utils/` (API error helpers, auth helpers). Navigation and global search entries are declared in `nav-items.ts` and `searchable-items.ts`.

Adding a language means a resource file `Features/Localization/Core/Resources/<code>.json` with every English key, a `LanguageCatalog` entry, the code in `i18n/config.ts` and a flag at `public/assets/images/flags/<CODE>.svg`; `i18n/locales.test.ts` fails when `i18nConfig.locales` differs from the backend's resource files. The CLI's `-m false` (default) mode ships English only — it deletes the non-English resource files, reduces `i18n/config.ts` to `['en']` — so check the generator's locale list when changing this.

The component example pages (`app/[lang]/(app)/ui/`; `app/[lang]/admin/ui/` in the user-facing template) ship only with the CLI's `-e true`. The default, `-e false`, deletes them, removes the code between `// efn:examples:start` / `// efn:examples:end` markers (`/* … */` in CSS) elsewhere in the web app, and drops the `page.ui.*`, `navigation.components`, `navigation.ui<Name>` and `search.ui<Name>` keys. A new example page keeps to those key names and marks what it adds outside its directory; see `template-maintenance`.

## Task guides

`.claude/skills/` holds step-by-step guides for the recurring tasks here. Consult the matching one before writing code.

- Cross-cutting: `coding-conventions`
- API: `backend-feature`, `backend-endpoint`, `backend-entity`, `backend-tests`, `multi-tenancy`, `permissions`, `feature-management`, `settings`, `background-jobs`, `file-storage`, `notifications`
- Web: `rtk-query-api`, `frontend-page`, `frontend-crud`, `ui-component`, `redux-state`, `localization`, `frontend-tests`
- Spanning both: `api-error-handling`
- User-facing template only: `seo` (public pages and the `Seo` slice; the multi-tenant template leaves it out, as the user-facing one leaves out `multi-tenancy` and `feature-management`)
- Committing: `commit` — stages deliberately and commits as the configured git user, with no co-author or attribution trailer
- Process: spec-driven development — `specs/README.md`, the `.claude/commands` (`/orient`, `/feature`, `/fix`, `/auto`, `/queue`, `/spec`, `/spec-split`, `/check`, `/verify`, `/ship`, `/review-diff`, `/trace`, `/pr-msg`), and the agents in `.claude/agents`
- This repository and the CLI: `new-project` (scaffolding), `template-maintenance`

Every skill except those last two ships to generated projects, so keep them generic.
