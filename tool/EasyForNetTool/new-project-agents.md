# AGENTS.md

This file guides every coding agent working in this repository. Claude Code reads it through
`CLAUDE.md`, which imports this file and adds what only Claude Code has.
<!-- efn:harness:any:start -->
Every other harness this project enables reads it as it is.
<!-- efn:harness:any:end -->

**Nested guides.** A directory below may carry its own `AGENTS.md` with rules for the files in it.
Not every agent loads those by itself, so read the one that applies before changing files there:

- `.claude/AGENTS.md`: the agentic layer (agents, commands, skills, hooks, memory).
- `scripts/AGENTS.md`: the tooling scripts and their rules.
- `src/frontend/web/AGENTS.md`: the Next.js version notice for the web app.

**One source.** `.claude/` (skills, agents, commands) is the one place the agentic layer is edited,
and Claude Code reads it as it is. `pnpm agents:sync` writes what is derived from it: the manifest
`.agents-sync.json` (the files the sync owns), the MCP deny rules in `.claude/settings.json`, and a
copy for each other harness that `harnesses.enabled` in `agentic.config.json` turns on.
<!-- efn:harness:none:start -->
While that list is empty it writes no copy; `pnpm agents:enable <name>` turns one on (see
`README.md`).
<!-- efn:harness:none:end -->
<!-- efn:harness:any:start -->
Never edit a copy: change the source under `.claude/`, run `pnpm agents:sync` and commit both.
<!-- efn:harness:any:end -->
`pnpm agents:sync --check`, a gate step, fails when anything it writes no longer matches.
<!-- efn:harness:any:start -->
The copies:

<!-- efn:harness:any:end -->
<!-- efn:harness:codex:start -->
- Codex: `.agents/skills/` (every skill, and each command as a skill Codex runs as `$<command>`;
  commands become skills for Codex alone) and `.codex/` (agents, `config.toml`, rules, `hooks.json`).
<!-- efn:harness:codex:end -->
<!-- efn:harness:opencode:start -->
- OpenCode: `.opencode/` (agents, commands, the guard plugin) and `opencode.json`; it reads the
  skills from `.claude/skills/` itself.
<!-- efn:harness:opencode:end -->

## Project layout

- `src/backend/Source` — ASP.NET 11 API built on FastEndpoints, EF Core (PostgreSQL) and Hangfire.
- `src/backend/Tests` — xUnit v3 integration tests that boot the real API host.
- `src/frontend/web` — Next.js 16 App Router frontend (React 19, Redux Toolkit Query, Tailwind).

## Commands

Backend:

```sh
dotnet tool restore                 # restores dotnet-ef pinned in .config/dotnet-tools.json
dotnet build EasyForNet.slnx
dotnet ef migrations add <Name> --project src/backend/Source
dotnet ef database update --project src/backend/Source
dotnet run --project src/backend/Source   # needs PostgreSQL and Redis (ConnectionStrings:Redis)
pnpm dev                                 # ports: DEV_PROXY_PORT / DEV_WEB_PORT / DEV_API_PORT in the root .env; a port something else holds is refused with a free one to move to
pnpm dev                                 # from the repository root: the whole app — PostgreSQL + Redis (Docker), the API on :5000, then the web app (next dev on :3001) behind the dev proxy on :3000 once the API's /health answers; open http://app.localhost:3000 or http://default.localhost:3000. The API runs under `dotnet watch`: an edit hot reload can apply reaches it at once, and one it cannot apply — or one to code that runs only at startup (a feature's `AddServices`, an endpoint's `Configure`, a validator; `HotReload/StartupCodeReloadHandler.cs` names the types the host builds once at startup) — restarts it by itself (scripts/dev.mjs, scripts/serve-api.mjs, scripts/dev-proxy.mjs; --no-docker, --api-only, --web-only, --no-watch for a plain `dotnet run`)
pnpm stop:api                            # from the repository root: stop this checkout's running API, and the `dotnet watch` host that would start it again, before a build (it locks bin/ on Windows)
pnpm stop                                # from the repository root: stop this checkout's whole running app — `pnpm dev` (any mode), the dev proxy, `next dev`, the browser-check stack and the API with its `dotnet watch` host (scripts/stop-app.mjs)
pnpm stack up|status|down                # from the repository root: the app for a browser check — API, next dev and dev proxy, detached on free ports (scripts/stack.mjs); `down` stops it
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
pnpm gate                           # build, backend tests, web lint/tsc/vitest, engine + hook tests, next build
pnpm gate --fast                    # the same without the production web build
pnpm gate --changed --plan          # which steps the working tree's changes reach, without running them
pnpm verify --autostart             # the gate steps the diff reaches, plus the live API smoke check when src/backend/Source changed
pnpm verify --full                  # the same with every gate step
pnpm audit:deps                     # known vulnerabilities in the npm and NuGet packages: high and critical fail (needs the network)
```

`pnpm audit:deps` is not part of the gate or `verify`, so a new advisory never turns an unrelated change red. An advisory with no usable fix is accepted for a while in `audit.accepted` of `agentic.config.json` (`id`, `reason`, `expires`), and fails again after that date.

GitHub Actions runs the same checks on every pull request and on `main` (`.github/workflows/`): `ci.yml` runs `pnpm gate --only api|web|engine` as three parallel jobs, the API one against a PostgreSQL service container named by environment variables, and a fourth that builds every tracked `Dockerfile` with its own directory as the context, which the gate never does; `audit.yml` runs `pnpm audit:deps`, weekly too. Every action is pinned to a full commit SHA with its version in a comment; `scripts/tests/workflows.test.mjs` holds the files to it. The API job needs the initial migration committed: the backend tests build their database from it.

`.github/dependabot.yml` has Dependabot propose npm, NuGet, Dockerfile, compose and Actions updates weekly: minor and patch together in one pull request per ecosystem, a major on its own. A new project, Dockerfile or compose file is added to its list, which `scripts/tests/dependabot.test.mjs` checks. Postgres and caddy are each named in a Dockerfile under `docker/` and in the compose files, which are two ecosystems, so their updates arrive as two pull requests that must be combined on one branch: `scripts/tests/backup.test.mjs` fails either one alone. It names the tags too, so a major also edits that test. `dependabot.yml` ignores PostgreSQL and Node image majors, which are moved by hand: a PostgreSQL one needs a data migration first and also changes the service image in `ci.yml`, a Node one also changes `node-version` in the workflows.

The API that `verify` starts for the live check waits on `scripts/pg-ready.mjs` and `scripts/redis-ready.mjs` (a TCP probe of `ConnectionStrings:Redis`), both listed under `verify.service.dependsOn` in `agentic.config.json`. It never reuses a stale API: every script that starts one records it in `.agent-runs/api-<port>.json` with its pid and a fingerprint of the backend source it serves (`scripts/lib/api-freshness.mjs`), and before adopting an API already running on its port, `verify` asks `scripts/api-fresh.mjs` (`verify.service.freshness`) — one the source has moved past is stopped and replaced on the same port, and one with no record is never adopted. `pnpm stack up` checks its recorded stack the same way before reusing it.

## GitHub account

Each developer chooses the account `gh` acts as in their clone with `git config agentic.githubAccount <login>` (never committed; `--global` or an `includeIf` block works too), falling back to the shared `project.githubAccount` in `agentic.config.json` (`null` here) and, with neither, to whatever account `gh auth switch` made active globally. The chosen account's token, read from the OS keyring by `gh auth token --user` (`scripts/gh-token.mjs`, `scripts/lib/gh-account.mjs`), is exported as `GH_TOKEN`. Each agent harness puts it in the session's environment, so every shell command of the session uses it (`pnpm pr` included): Claude Code through its SessionStart hook (see `CLAUDE.md`), as direnv's `.envrc` does for a terminal.
<!-- efn:harness:codex:start -->
Codex gets it from the launcher `pnpm agent codex [its arguments]`, which starts Codex with `GH_TOKEN` in its environment.
<!-- efn:harness:codex:end -->
<!-- efn:harness:opencode:start -->
OpenCode's project plugin sets it for each shell OpenCode starts, and `pnpm agent opencode` starts OpenCode with it as well.
<!-- efn:harness:opencode:end -->
When that account is not signed in to `gh` on the machine, `gh` stays on the global account. Terminal setup (direnv's `.envrc`, the PowerShell profile hook) is in `README.md` under "GitHub account" — never switch the global account with `gh auth switch`.

## MCP servers

`.mcp.json` gives every session three MCP servers, which `enabledMcpjsonServers` in `.claude/settings.json` turns on for Claude Code.
<!-- efn:harness:codex:start -->
Codex gets the same servers from `.codex/config.toml`, which `pnpm agents:sync` writes from it.
<!-- efn:harness:codex:end -->
<!-- efn:harness:opencode:start -->
OpenCode gets the same servers from `opencode.json`, which `pnpm agents:sync` writes from it.
<!-- efn:harness:opencode:end -->
Each one starts through a wrapper in `scripts/mcp/`. `.mcp.json` itself names no credential: at start-up, the PostgreSQL and Redis wrappers read the connection strings from `src/backend/Source/appsettings.Development.json` and pass them in the server's environment, never in argv.

- **`postgres`**: Postgres MCP Pro in `restricted` mode, which means read-only transactions with a time limit. SQL sent through MCP is not seen by the shell guards, so this mode is the only thing refusing a write. Schema changes still go through EF migrations.
- **`redis`**: the official Redis MCP server. It has no read-only mode, so every tool that writes (`set`, `delete`, `expire`, …) must never be called. They are listed once, in `hooks.deniedMcpTools` in `agentic.config.json`, and `pnpm agents:sync` writes that list into Claude Code's `permissions.deny` in `.claude/settings.json`, so Claude Code does not offer the tool.
  <!-- efn:harness:codex:start -->
  Codex gets the list as `disabled_tools` in `.codex/config.toml`, and does not offer the tool either.
  <!-- efn:harness:codex:end -->
  <!-- efn:harness:opencode:start -->
  OpenCode gets the list as rules in `opencode.json`, and does not offer the tool either.
  <!-- efn:harness:opencode:end -->
  This matters since this Redis holds the API's sessions.
- **`playwright`**: Microsoft's Playwright MCP, headless (`--headless`), with a fresh profile each session (`--isolated`) and its output in the git-ignored `.playwright-mcp/`. It reaches the app on the hosts below once `pnpm dev` runs. A browser check ends with `browser_close`, so the browser does not hold memory for the rest of the session; the next browser call starts a fresh one.

The PostgreSQL and Redis servers need `uv` (`uvx`) on the PATH, and a wrapper that cannot start says why on stderr.

## Local sign-in (browser testing)

Two accounts are seeded on first run. Locally (Development and Testing) both use the password `Admin#123`:

| Account | What it is | Sign in at | Password |
|---|---|---|---|
| `admin` | the platform account (`IsPlatform`, no membership, so it works in platform scope only until it is added to a tenant) | `http://app.localhost:3000` | `Admin#123` |
| `tenantadmin` | the Default tenant's administrator | `http://default.localhost:3000` | `Admin#123` |

The password comes from the `Seed` section of the appsettings files (`PlatformAdminPassword`, `TenantAdminPassword`). It is applied only when an account is created, so changing it later in the app or in the settings won't change an existing account. Production seeds both accounts with the random `SEED_ADMIN_PASSWORD` from the root `.env`; never write that value anywhere. The API refuses to start on `Admin#123` outside Development/Testing.

## Backend architecture

**Vertical slices under `Features/`.** Each feature is `Features/<Feature>/{Core,Endpoints}`:

- `Core` holds entities (`Core/Entities`, EF configuration in `Core/Entities/Configuration`), services, settings, and the feature's `IPermissionDefinitionProvider`.
- `Endpoints/<Area>` holds one file per endpoint plus an `<Area>Group.cs` that owns the route prefix.
- `<Feature>Feature.cs` implements `IFeature.AddServices`. `Helper.AddFeatures` reflects over the assembly at startup and calls it — features are never registered by hand in `Program.cs`.

**One endpoint = one file.** `Features/Identity/Endpoints/Users/UserCreateEndpoint.cs` is the canonical shape: the `sealed class ...Endpoint : Endpoint<TReq, TRes>`, its `...Request`, a FluentValidation `...Validator : Validator<TReq>`, the `...Response`/DTOs, and the Riok.Mapperly `[Mapper] partial class ...Mapper` all live together. Types are internal where possible; `Meta.cs` grants `InternalsVisibleTo` to the test project so tests can reference them.

**Global usings live in `Meta.cs`** (FastEndpoints, FluentValidation, Mapperly, EF Core, the `ShareData`, `Base.Dto` and `Permissions` namespaces, …). Do not re-add those per file; add new project-wide ones there.

**Feature isolation is enforced by tests.** `Tests/Architect/FeatureDependencyTests` fails if a type under `<RootNamespace>.Features.X` depends on a type under `<RootNamespace>.Features.Y` unless that type is marked `[AllowOutside]`. `[NoDirectUse]` (with `[BypassNoDirectUse]` as the escape hatch) enforces consuming a class through its interface. `Tests/Architect/Features/Feature{A,B}` are fixtures that exercise the rules themselves — not real features.

**Permissions** are string constants in `Permissions/Allow.cs`, declared as a hierarchy by each feature's `IPermissionDefinitionProvider`, enforced on endpoints via `Permissions(Allow.X)`, and reconciled into the database by `ShareData/DataSeeder` on every startup (adds/renames/deletes rows and strips deleted permissions from roles). Adding a permission means: constant in `Allow.cs` → definition in the provider → mirror the constant in `src/frontend/web/allow.ts`. A definition may also call `.RequireFeatures(...)` — see **Features (entitlements)** below.

Each definition also carries a `PermissionScope` — `Tenant` (the default), `Platform` or `Both` — and `SessionGrants` narrows the permissions a session is created with to the scope it acts in: `Platform` + `Both` acting in no tenant, `Tenant` + `Both` acting inside one, nothing at all for an ordinary account with no tenant. Which roles count follows the scope too: inside a tenant only that tenant's own roles, in no tenant only the platform roles (`Role.TenantId == null`) — so a platform role holds only `Platform` + `Both` permissions (`ChangePermissionsEndpoint` refuses a `Tenant` one with `tenantPermissionNotGrantable`, as it refuses a `Platform` one on a tenant role). **Permissions are the only authorization input**, so a tenant-scoped operation is kept out of platform scope by declaring a `Tenant`-scoped permission and by nothing else — there is no endpoint attribute beside it. The separate `User.IsPlatform` column names the account's tier, travels as the `is_platform` claim, and is read only where the tier itself is the question — sign-in, leaving a tenant for platform scope, what tier a newly created account gets, and who a tenant administers. The Hangfire dashboard at `/hangfire` is gated like any endpoint, on a permission: `HangfireAuthorizationFilter` admits a session holding the `Platform`-scoped `Hangfire.Dashboard` (`Allow.Hangfire_Dashboard`, declared by `Permissions/AdministrationPermissionsProvider.cs`), which the seeded platform administrator role holds and which a session acting inside a tenant never carries; after an upgrade that adds it, an administrator signed in beforehand gets it once the session is next renewed or after signing in again. `IsPlatform` is no standing inside a tenant: a platform account enters only a tenant it is a member of, and acts there on the roles that membership holds. Nor is it administered from inside one: `IUserService.TenantUsers()`, the tenant member endpoints and the role user counts leave platform accounts out unless the caller is a platform account acting in no tenant, so a tenant's administrators can neither see, add, re-role, remove, edit nor delete one.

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
mirror the constant in `src/frontend/web/feature-names.ts`. **Every feature ships enabled by
default**, so an installation that has sold nothing behaves as though the system were not there.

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

**Audit log.** `AuditInterceptor` (the `Audit` slice) writes an `AuditLog` entry for every `[Audited]` record a request creates, updates or deletes, in the same save, so the change and its entry are both stored or neither is. Every entity declares `[Audited]`, with the properties that name a row, or `[NotAudited("reason")]` (`AuditDeclarationTests`), and a property may be `[AuditHidden]` (the entry says only that it changed) or `[AuditIgnored]` (left out). `AppDbContext` refuses to update or delete an entry. In a session acting in no tenant, or with no session, the entry goes to the platform's log (`TenantId` null); inside a tenant it goes to the changed record's tenant (a tenant's own row counts as its own), else the session's. That is read from the session's claim, never from `ITenantContext`. An entry about an account (`[Audited(Account = nameof(UserId))]`: users, account-owned files, memberships, role assignments) is held to more, because a tenant's log never identifies a platform account: a platform account's always goes to the platform's log, and one whose record names no tenant goes to the session's tenant only when the account is its member, counting a membership the same save adds or removes (`AuditSave.LogTenant`). A soft delete is recorded as a deletion, values over 1,000 characters are cut and marked, and an update that changes no recorded value writes nothing. A slice shapes how its own kinds are recorded by implementing the `[AllowOutside]` `IAuditContributor` (discovered by reflection, registered as a singleton): Identity folds `UserRole` and `RolePermission` into the user's `roles` and the role's `permissions` by name, Tenancy names a membership by its account, and Settings expands `SettingValue.Values` per property, withholding `[SecretSetting]` and undeclared ones. The interceptor cannot see `ExecuteUpdate`, `ExecuteDelete` or raw SQL, so a request that changes a recorded kind loads the rows and saves them instead (`FeatureValueStore.DeleteAllAsync`), and it reads old values from the change tracker, so a row to be edited is loaded tracked. Seeding and jobs have no `HttpContext` and are not recorded.

**Auth.** A `Jwt_Or_Cookie` policy scheme picks JWT bearer when an `Authorization: Bearer` header is present, cookies otherwise. **A token or auth cookie carries only who the caller is (`ClaimTypes.NameIdentifier`) and which session (`sid`)**; everything else — username, email, tier, acting tenant, roles, permissions — is a `SessionRecord` in `ISessionStore` (`Features/Identity/Core/Sessions`). The store is Redis (`ConnectionStrings:Redis`, every key prefixed with `Redis:InstanceName`) in every environment but `Testing`, where one in-memory store is shared by the whole run so the tests need only PostgreSQL. Sign-in, refresh and tenant switch/exit go through `ISessionIssuer`, which computes the session with `SessionGrants` and writes it to the store for `Auth:RefreshTokenValidity`; refresh and switch/exit delete the session they replace.

**The notification hub** (`/hubs/notifications`, `Features/Notifications/Core/Push`) is behind the same authentication and session validation: its upgrade request answers 401 exactly when an HTTP request with the same credential would, and 503 `sessionStoreUnavailable` when the store is down. A browser authenticates it with the auth cookie; a bearer client passes `?access_token=`, which the policy scheme and the bearer handler honour on the hub's path alone (anywhere else the parameter is ignored), and which is kept out of the logs by pinning `Microsoft.AspNetCore.Hosting.Diagnostics` to `Warning` in `Program.cs`. An upgrade whose `Origin` is neither the request's own origin (its scheme and host) nor one of the `Web` domains (the list the CORS policy allows) is refused with 403 by `NotificationHubOriginMiddleware`, so another host on the same site cannot open the hub with a visitor's cookie; one with no `Origin` (a non-browser client) is let through. The upgrade is also bound to its host by `TenantHostSessionMiddleware`, like any other request. It is server-to-client only and WebSockets only; see the `notifications` skill.

**Cross-origin requests** (both templates; `Middleware/CrossOriginRequestMiddleware.cs`). The cookies are `SameSite=Strict`, which keeps them off another *site*'s requests but not off another origin's on the same site — a sibling tenant host, or a `docs.` page running someone else's script. So a POST, PUT, PATCH or DELETE that carries the auth cookie or the refresh-token cookie (`refreshToken`) is refused with **403 `crossOriginRequest`** unless its `Origin` — or, with none, its `Referer` — is the request's own origin: scheme, host (ignoring case) and port, a default port written or not, as the forwarded headers leave the request (the dev proxy and Caddy pass the visitor's `Host` through and set `X-Forwarded-Proto` and `-Host`; behind Coolify, Caddy trusts Traefik's, so the API sees `https` and the visitor's host). `Origin: null` (a sandboxed or opaque origin) and anything unparsable are refused. A request with neither header is let through: non-browser clients send neither and carry no visitor's cookie, and a browser always sends `Origin` on a cross-origin request that changes state. Not checked: a request carrying neither cookie (a bearer client's included), GET, HEAD and OPTIONS, an endpoint carrying `CrossOriginAllowed` metadata (`Options(x => x.WithMetadata(new CrossOriginAllowed()))` — only `security/csp-report`, which reads no identity), and the notification hub's endpoints (SignalR's `HubMetadata`, negotiate and connect alike), which keep `NotificationHubOriginMiddleware`. The web app's same-origin `/api` calls pass, and so do the Next server's `serverApiFetch` calls (GETs from Node, which send no `Origin`). It runs after the rate limiter, so 503 `sessionStoreUnavailable`, 403 `tenantHostMismatch` and the 429 come first, and before authorization, and it writes the shipped text for the request's culture (`CodedErrorResponse.WriteShippedAsync`), with no database work. An anonymous endpoint is checked like any other when a cookie rides along — sign-in, sign-out and refresh, and the sign-in ticket redemption, which keeps its own origin check for a request with no cookie, included. It is no CSRF-token scheme: a new endpoint that a browser must reach from another origin with cookies needs the metadata and a written reason. A bearer header beside a cookie excuses nothing: the CORS policy lets its allowed origins (`Web:DefaultDomain`, `Web:Domains`) send any header with credentials, and the refresh endpoint reads the refresh-token cookie whatever the header says, so a made-up `Authorization: Bearer` would otherwise let a script on such an origin mint tokens for the visitor; a real non-browser bearer client sends no `Origin` or `Referer` and passes that way. The comparison is with the request's own origin, never with `Web:Domains`, so a web app pointed at an API on another origin (an absolute `NEXT_PUBLIC_API_URL`) would be answered 403 on every cookie-carrying write: the web app reaches the API same-origin, at `/api`.

**Every authenticated request reads its session.** `SessionAuthentication` chains `SessionPrincipalValidator` onto both handlers' events, so it runs after the token or cookie authenticates and before authorization. It loads the session `sid` names: one that is missing, expired or belongs to another account than `NameIdentifier` fails authentication and answers 401; one that stands is projected by `SessionClaims.Project` onto the request's in-memory principal as the role, `permission`, `tenant_id`, `tenant_identifier`, `is_platform`, name and email claims the rest of the API reads. That projection is the only place a session becomes claims, so `Permissions(...)`, `ICurrentUserService`, `TenantContextProcessor` (which establishes the tenant from `tenant_id` alone, with no database read) and `GetInfoEndpoint` all see the stored session, never the token. A store that cannot be reached fails closed: `SessionStoreUnavailableMiddleware`, straight after `UseAuthentication()`, answers **503 `sessionStoreUnavailable`** — never 401, and never an anonymous pass. Sign-out deletes the caller's session as well as its refresh tokens, so the access token it signed out with answers 401 at once; it finishes even when the caller disconnects, and a store that fails during it leaves the deletion to a stored job (one already down when the request arrives answers 503).

**The host chooses, it never grants.** `ITenantHostResolver` (`[AllowOutside]`, `Features/Tenancy/Core/Hosting`) reads `Request.Host` against `Web:DefaultDomain`, the platform origin (`http://app.localhost:3000` in development), and `Web:TenantOriginTemplate`, whose first host label is `{tenant}` (`http://{tenant}.localhost:3000`): pure parsing, no database read, answering `Platform`, `Tenant(identifier)` (one label, compared case-insensitively) or `None` — an unknown host, or any host at all when the template is empty, which is how the `Testing` host and bearer clients on unknown hosts run. It also builds `TenantUrl(identifier)` (null under an empty template) and `PlatformUrl()`, resolves a host handed in as text (`ResolveHost`), and names `RequestOrigin(context)` — the tenant's origin on a tenant host, else the platform origin — which every emailed link is built from, so the password-reset and re-sent verification links point at the host the request came from, never at a signed-in caller's tenant. Anonymous `GET /tenants/host` tells the web app what its host names (`platform` — every host while the template is empty, `tenant` with name, identifier and status, or `unknown` for a host that is neither the platform's nor a tenant's while it is set, which the web app shows as naming no tenant — each plus `platformUrl`, the `tenantUrlTemplate` — null under an empty template — and `isSignupEnabled`, the platform's `General.IsSignupEnabled`; 404 `tenantNotFound` for an unknown or deleted tenant), anonymous `GET /tenants/tls-allowed?domain=` answers 200 only for the platform host or an existing tenant's (for a proxy issuing certificates on demand; 404 for everything while resolution is off), and `GET /account/get-info` reports each tenant's `url` and the `platformUrl`. The session stays the only authority: each `SessionRecord` carries its tenant's `TenantIdentifier`, projected as the `tenant_identifier` claim, and `TenantHostSessionMiddleware`, straight after `SessionStoreUnavailableMiddleware`, refuses an authenticated request — an endpoint or the hub upgrade — with **403 `tenantHostMismatch`** when on a tenant host its `tenant_identifier` is not the host's, or on the platform host its session acts in a tenant; `None` skips the check. It compares the projected claims and reads nothing else, so a store outage still answers 503 before it. Behind a proxy, `X-Forwarded-Host` is honoured (`ForwardedHeaders.XForwardedHost`) from the same proxies as the other forwarded headers.

**An access change revokes the affected sessions at once**, through the `[AllowOutside]` `ISessionRevocationService` — the only way another slice ends a session; nothing outside Identity touches `ISessionStore`. It runs after the change commits (it refuses to run inside an open transaction, so a rolled-back change revokes nothing) and deletes the `AuthToken` refresh rows before the store records, so the old access token answers 401 on its next request and its refresh token is refused:

| Change | Sessions ended |
|---|---|
| A user deactivated or deleted, or their password reset | every session of that user |
| A user's email change confirmed (`ConfirmEmailChangeEndpoint`) | every session of that user |
| A caller changing their own password | every session of that user but the current one |
| A user's roles changed (`UserUpdateEndpoint`) | that user's sessions in the scope acted in |
| A role's permissions replaced, or the role deleted | its holders' sessions in the role's scope |
| A member removed from a tenant, or their tenant roles replaced | that user's sessions in that tenant |
| A tenant suspended or deleted, its edition changed, or its feature values changed | every session in that tenant |
| A tenant's identifier changed (`TenantUpdateEndpoint`; an unchanged identifier revokes nothing) | every session in that tenant |
| An edition's feature values changed, or the edition deleted | every session in every tenant on it |

**An ended session also closes its hub connections.** Every deletion of a session record — each row above, sign-out, and the session replaced by refresh or by tenant switch/exit — goes through the `ISessionStore` that `PublishingSessionStore` wraps, which, once the store has deleted it, announces the ended `sid`s to every `[AllowOutside]` `ISessionEndedHandler` on every API instance: over Redis pub/sub on `ConnectionStrings:Redis` (channel prefixed with `Redis:InstanceName`) outside `Testing`, in process under it. Notifications' handler aborts every hub connection that `sid` authenticated. An announcement that fails is logged and never fails the sign-out, refresh, switch or revocation that made it.

A new endpoint that changes what a session may do — an account's activity, credentials or roles, a role's permissions, a membership, or a tenant's status or plan — must revoke the same way (profile fields such as the username do not revoke, and the email changes only through `account/change-email` and its confirmation by the new address, which revokes; a session keeps the values it was created with until it is replaced), and a new point that issues a session must go through `ISessionIssuer` and call `TokenService.RecordSessionTenant` and `TokenService.RecordSession` with the session and the `SecurityStamp` it was authorized under. `TokenService.PersistTokenAsync` then reads the stamp and what the session grants (roles, permissions, plan, membership and tenant, `ISessionIssuer.IsCurrentAsync`) once more, after the session and its refresh row are both stored, and refuses the sign-in, switch or renewal with 401 `sessionAccessChanged` when a change landed in the middle: its revocation may have run too early to find the new session. So a change that revokes looks up whose sessions to end after it has committed. Revocation is not atomic with the change, and most changes cannot be repeated to end what an outage left (a deletion, or roles and permissions already saved), so every endpoint revokes through `RevokeNowOrLaterAsync(service => service.Revoke…Async(…, CancellationToken.None))`: when the revocation fails, as it does while the session store cannot be reached, the endpoint still answers success and a Hangfire job is stored that ends the sessions, retried for over two hours. Until that job succeeds, an old access token works again once the store is back, for at most what is left of `Auth:AccessTokenValidity`; keep that setting under two hours, or raise the retries on `ISessionRevocationService` with it. A session signed in to or renewed between the store coming back and the job's next attempt, five minutes at most, ends with the rest. What revokes nothing — `DataSeeder`'s startup reconciliation, the `FeatureManagement` configuration section — reaches a session when it is next replaced. Refresh still re-examines the account: `TokenService.SetRenewalPrivilegesAsync` refuses a deactivated account and a refresh token issued before the account's `SecurityStamp` last changed, and drops a tenant that has been suspended, deleted or left, renewing the session without one rather than ending it. `Auth:AccessTokenValidity` bounds the access token and the auth cookie alike — the cookie is configured with `SlidingExpiration = false` so a browser goes through that refresh on the same clock as a bearer client. Sign-up creates a tenant, so it is open only while the platform's `General.IsSignupEnabled` (a `[PlatformSetting]`, off by default) is on — refused otherwise with 403 `signupDisabled` before anything is looked up, and reported to the web app as `isSignupEnabled` by `GET /tenants/host` — and it answers only on the platform host or under `None` and refuses a tenant host with 400 `tenantHostMismatch`; its verification email links to the new tenant's origin (`Web:DefaultDomain` under an empty template). A tenant identifier is its host's first label, so `TenantValidationRules.TenantIdentifier(...)` — the one rule sign-up, tenant create and tenant update share — refuses `app`, `www`, `api`, `admin`, `mail`, `smtp`, `static`, `cdn`, `status`, `help`, `docs`, `hangfire` and the platform host's own first label with `tenantIdentifierReserved`. Sign-in picks the tenant from the host first. On a tenant host the tenant is the host's, for platform accounts too, through the same `tenantNotFound` / `notTenantMember` / `tenantSuspended` checks, and a `TenantIdentifier` naming another tenant is refused with `tenantHostMismatch`; on the platform host a platform account signs in with no tenant (naming one is `tenantHostMismatch`) and an ordinary account is refused with `tenantHostRequired`. Under `None`, sign-in puts an ordinary account into exactly one tenant — its single active membership, or the `TenantIdentifier` it supplies — and refuses with `tenantRequired` otherwise; a platform account signs in with no tenant unless it names one. `POST /tenants/switch` and `POST /tenants/exit` answer 403 `tenantHostMismatch` on a resolved host — there, changing tenant is navigating to another host and signing in — and work as before under `None`, which is what bearer clients use. Every tenant a session enters — at sign-in, on `POST /tenants/switch` and at refresh — needs a live membership of it, whatever the account's tier; a platform account returns to platform scope through `POST /tenants/exit`. Refresh tokens, forgot-password tokens and notifications past `Notifications:RetentionDays` are cleaned by Hangfire recurring jobs registered at the end of `Program.cs`.

**Errors.** Endpoints call `this.ThrowError(ErrorCodes.X)`, naming only the code — never an English message, which would drift from what `error.server.<code>` ships and would have to be kept in step across every resource file by hand. `ErrorCodes` members (`ErrorHandling/ErrorCodes.cs`) are `public static readonly ErrorCode` values, `ErrorCode` (`ErrorHandling/ErrorCode.cs`) a `readonly record struct` wrapping the code string with deliberately no implicit conversion to `string` — read `.Value` where a plain string is actually required (a `switch` case, an attribute argument, `WithErrorCode(ErrorCodes.X.Value)`). The coded overloads are extensions on `EndpointExtension`, called through the `this.` receiver: FastEndpoints' `Endpoint<TRequest,TResponse>` declares its own `ThrowError` overloads, none taking an `ErrorCode`, so `this.ThrowError(ErrorCodes.X)` binds the extension, while a bare `ThrowError(ErrorCodes.X)` never considers extensions and does not compile. The missing implicit conversion to `string` is what keeps it that way — with one, FastEndpoints' `ThrowError(string message, int? statusCode)` would become applicable and win, sending the code as the message. FastEndpoints serializes ProblemDetails with the error code included, and `ExceptionProcessor` / `ToLargePayloadProcessor` / `UnsupportedMediaTypeResponseProcessor` are wired globally in `Program.cs`. `Program.cs` also installs ASP.NET's request-localization middleware ahead of `UseFastEndpoints` — `Accept-Language` only, supported cultures the shipped resource files, default `en` — and a business error, one whose code carries an `error.server.<code>` resource key (a `ThrowError` call, a validator rule declared with `.WithErrorCode(ErrorCodes.X.Value)`, `featureDisabled`/`featureLimitExceeded`, payload-too-large, the DB-error mapping, and the generic 500 outside Development), is served in that culture through `ErrorLocalization.LocalizeErrorAsync`, an extension over the narrow `IErrorMessageLocalizer`: `LocalizingResponseSerializer` (installed as `Serializer.ResponseSerializer`; FastEndpoints 8 passes the response modifier `null`) calls it to rewrite a ProblemDetails response's `errors[].reason` (and `detail`, where it mirrors one error), while `ExceptionProcessor` and `ToLargePayloadProcessor` call it directly for the responses they build by hand. `TenantContextProcessor` is registered ahead of `ToLargePayloadProcessor` precisely so a 413 already has a resolved tenant scope to read overrides from; the permission refusal `AuthorizationRefusalResultHandler` answers with runs inside `UseAuthorization`, ahead of every FastEndpoints pre-processor, so for that one case `LocalizeErrorAsync` falls back to reading the session's own `tenant_id` claim the same way `TenantContextProcessor` does (`TenantContextProcessor.ReadSessionTenantId`), used for nothing but choosing which override text applies. A failure resolving the message (the database being unreachable, say) is logged and answered with the shipped English text for the code, read straight off the resource store with no database involved — or, for a code with no resource key (a plain FluentValidation rule), the message as written — rather than turning a classified error into an unrelated 500. A message's `${propertyName}` is filled with that field's own localized label — a `Normalized` suffix stripped, first letter lowercased — falling back to the raw field name when no such label is shipped. A plain FluentValidation rule with no `ErrorCodes` constant behind it (`NotEmptyValidator`, …) has no resource key and is left exactly as FluentValidation wrote it; FluentValidation's own per-culture default messages (its `LanguageManager`) are deliberately left enabled rather than disabled, so such a rule still varies by the ambient `CurrentUICulture` the request-localization middleware sets, independently of this mechanism.

**Startup guards** worth knowing before changing configuration: the JWT key, issuer and audience placeholders of `appsettings.json` (`JwtSetting.PlaceholderKey`, `PlaceholderIssuer`, `PlaceholderAudience`; the production stacks pass `JWT_ISSUER` and `JWT_AUDIENCE` from `.env`, the public URL when empty) and the local seed password `Admin#123` (`SeedSetting.LocalPassword`, in either `Seed` value) are rejected outside Development/Testing, a missing `ConnectionStrings:Redis` is rejected outside Testing (a Redis that is configured but down does not stop startup — requests answer 503 `sessionStoreUnavailable` until it is back), `Database:ApplyMigrationsOnStartup` defaults to true only in Development/Testing, `Web:TenantOriginTemplate`, when set, must hold exactly one `{tenant}`, as the whole first host label, and parse as an absolute URI once substituted (`Testing` forces it empty in `Program.cs`), and the `Payload`/`Web`/`Auth`/`Notifications`/`Seed` options are `ValidateOnStart` (`Seed:PlatformAdminPassword` and `Seed:TenantAdminPassword`, the passwords the seeded administrators are created with, must be 8 to 50 characters) (`Notifications:RetentionDays`, default 90, and `Notifications:MaxConnectionsPerUser`, default 20 hub connections per account per API instance, must both be greater than zero). Behind reverse proxies in other containers, `ForwardedHeaders:TrustPrivateNetworks` makes the API honour their `X-Forwarded-*` headers (`For`, `Proto` and `Host`) from proxies on private networks only (10/8, 172.16/12, 192.168/16, loopback, IPv6 ULA and link-local; only a loopback proxy, one hop, is trusted otherwise), with no forward limit, so `X-Forwarded-For` is walked back past every trusted hop (Coolify's Traefik, then Caddy) to the first public address: the visitor's, which an entry the client wrote itself cannot replace (`Middleware/ForwardedHeadersSetup.cs`). Rate limits are described under **Rate limiting** below. `DataProtection:KeysPath` persists the Data Protection key ring — which encrypts `[SecretSetting]` values — to a directory that must outlive the container; `docker-compose.prod.yml` sets both `ForwardedHeaders:TrustPrivateNetworks` and `DataProtection:KeysPath`. The notification hub scales out through a Redis backplane on `ConnectionStrings:Redis`, its channels prefixed with `Redis:InstanceName`. Under `Testing` the host additionally runs no Hangfire worker and no hub backplane (hub pushes stay in process), logs at `Warning` and applies no effective request rate limit (`Middleware/RateLimitPolicies.cs` for the limits) — defaults that live in code because `appsettings.Testing.json` is not in source control.

**Backups** (`docker/backup.Dockerfile`, `docker/backup/`): the `backup` service of both production stacks writes a `pg_dump` and tars of the uploads and the Data Protection keys into the `backups` volume every night (`BACKUP_SCHEDULE`, `BACKUP_RETENTION_DAYS`), copies each to an S3-compatible bucket when the four `BACKUP_S3_*` values are set, and restores one with `restore-backup`, which refuses a database that has tables without `--replace`. Anything new that must survive losing the server (another volume, another store) is added to `backup-now` and `restore-backup`. The restore drill is in `README.md`.

**Health endpoints** (`Middleware/HealthEndpoints.cs`, all anonymous): `/health` runs no check and keeps its old meaning — the process answers — for `pnpm dev`, the live checks and the smoke check, and in Development its body names the checkout the host runs from (`DevelopmentHealthResponse`); `/health/live` is the same answer for an orchestrator, touching no dependency; `/health/ready` runs the checks tagged `ready` — PostgreSQL (`PostgreSqlHealthCheck`, `Database.CanConnectAsync` through `AppDbContext`) and Redis (`RedisHealthCheck`, a PING over the session store's `IConnectionMultiplexer`, registered everywhere but Testing, which has no Redis) — and answers 503 when one fails, with a body of names and statuses only (`{"status":…,"checks":{"postgresql":"Healthy",…}}`): a check's description or exception can name a host or hold a connection string, so it is logged, never written. The reverse proxies route `/health` alone to the API; the `/health/*` paths are probed inside the network. In `docker-compose.prod.yml` and `docker-compose.coolify.yml` every service has a healthcheck (the API's requests `/health/ready` over bash's `/dev/tcp`, since the aspnet image has no curl or wget; the web app's fetches a static file with `node`; Caddy's asks its admin endpoint with `wget`, so an API outage never marks the proxy or the web app unhealthy and Coolify's Traefik keeps routing to them), and `depends_on: condition: service_healthy` starts them in order: postgres and redis, then the API, then the web app, then the proxy. Each service also carries a memory and a CPU limit sized to fit the 2 GB the VPS deploy requires, and a rotated `json-file` log (`max-size`/`max-file`); postgres, redis and caddy (in `docker/coolify-proxy.Dockerfile` too) are pinned by digest with the tag beside it; Dependabot proposes the updates, and the Dockerfile and compose digests of one image move together.

**Security headers and CSP reports.** Caddy sets the response headers on everything it serves, the API's and the web app's alike — `docker/Caddyfile` (a `header` block in the `app_routes` snippet both sites import) and `docker/Caddyfile.coolify`: `X-Content-Type-Options: nosniff`, `Referrer-Policy: strict-origin-when-cross-origin` (reset and confirm links carry `?token=`), `X-Frame-Options: DENY`, a `Permissions-Policy` turning off camera, microphone, geolocation, payment, USB and similar device features, and `Strict-Transport-Security: max-age=31536000; includeSubDomains`; it removes `Server` and `X-Powered-By`, and deleting a field is what defers the block until the response is written, so the values replace whatever the upstream set. The API sets none of these itself, so `pnpm dev` (whose dev proxy adds nothing) does not show them; `scripts/tests/deploy-vps.test.mjs` pins them in each file. The web app's report-only Content-Security-Policy (see the frontend write-up) names `report-uri /api/security/csp-report`, answered by `Features/Security/Endpoints/Security/CspReportEndpoint.cs` (`POST security/csp-report` under the `api` route prefix): anonymous, under its own `csp-report` rate-limit policy (below), it reads the raw body itself rather than binding it — browsers send `application/csp-report` (`{"csp-report":{…}}`) or the Reporting API's `application/reports+json` (an array of `{"type":"csp-violation","body":{…}}`; other report types are ignored, at most 20 read per body), and no content type is refused. A body over 8 KB is refused 413 `payloadTooLarge` — from its `Content-Length` before any of it is read, or as soon as a body of undeclared length passes the limit. Only the first violation of a body is logged, at Warning, with its directive, blocked URI, document URI, source file and line and disposition and a count of the rest — anybody can post here, so one line per request and the tight per-address limit are what keep an address from flooding the log — sanitized by `Features/Security/Core/CspReportReader.cs`: every URL loses its query, fragment and user information (a reset page's `?token=`), every value its control, format and line- or paragraph-separator characters (U+2028, U+2029), and each is cut at 256 characters; nothing is stored and the answer is 204. A body that is not a report of either shape (malformed JSON included) is answered 204 as well, logged at Debug only: the browser ignores the answer, and a coded 400 would serve nobody. It carries no credential of its own; a browser may send the session cookie with a report, from whatever origin, which changes nothing, since the endpoint reads no identity — which is why it alone is exempt from the cross-origin check (`CrossOriginAllowed`, see **Cross-origin requests**).

**Rate limiting** (`Middleware/RateLimitPolicies.cs`, registered by `AddAppRateLimiter` in `Program.cs`). Every request is counted in the global limiter, 300 a minute per `u:<userId>` for a signed-in caller or `ip:<address>` otherwise — an IPv6 address by its `/64` prefix (`ip:2001:db8:1:2::/64`), since one subscriber holds a whole `/64`, and an IPv4-mapped one as its IPv4 address (`Middleware/RateLimitPartitionKey.cs`), and an endpoint may opt into one named policy on top with `Options(x => x.RequireRateLimiting(RateLimitPolicies.X))` — ASP.NET counts both, so a policy can only be stricter than the global limit: **`auth-strict`** (10 a minute per address) on `account/token`, the refresh-token endpoint (`TokenService`, through `o.Endpoint(..., ep => ep.Options(...))`), `account/reset-password`, `account/verify-email`, `account/confirm-email-change` and `account/sign-in-ticket/redeem`; **`email-send`** (10 per 15 minutes per address the request came from) on `account/forget-password`, `account/resend-verify-email` and `account/signup`, whose handlers also count the email address they mail (the new account's, for sign-up, once its username and tenant identifier are free so a mistyped one spends nothing; the email or username named, for resend), normalized as `User` normalizes it, against `Middleware/EmailAddressRateLimiter.cs` (3 per 15 minutes per address, an injected singleton asked with `TryAcquireAsync` after validation and before any lookup that differs between a known and an unknown address, so the refusal is identical whether or not an account holds it; its buckets are partitions of one `PartitionedRateLimiter` keyed by a fixed-size SHA-256 of the address, dropped once idle past their window, so its memory stays bounded); **`csp-report`** (30 a minute per address, inside the global limit) on the browser's `security/csp-report`, whose every request is logged; **`upload`** (a token bucket per caller of 30, refilled one token every 2 seconds) on `files/upload`; **`public`** (600 a minute per address) on the anonymous reads the web server makes for every page, `localization/*`, `tenants/host` and `tenants/tls-allowed` — the one exception to counting both: the global limiter skips a `public` route, so an address that has spent its global allowance still gets translations and the tenant host and its pages render. **`export`** (5 a minute per caller) is never opted into: the global pre-processor `Processors/ExportRateLimitProcessor.cs` counts every bound request that is an `IListRequestDto` with `All = true` (query or body alike) against a keyed singleton limiter (`RateLimitPolicies.ExportLimiterKey` — a service key, not a policy name), so every list endpoint is covered and a paged request never is. Each limiter keeps its own partitions, so keys need no policy prefix. Figures come from configuration — the global `RateLimit:PermitLimit`/`RateLimit:WindowMinutes`, a fixed-window policy `RateLimit:<Policy>:PermitLimit`/`WindowMinutes` (`AuthStrict`, `CspReport`, `EmailSend`, `Export`, `Public`; PascalCase so the key works as an environment variable), the per-email-address count `RateLimit:EmailSend:AddressPermitLimit`/`AddressWindowMinutes`, the bucket `RateLimit:Upload:TokenLimit`/`TokensPerPeriod`/`ReplenishmentPeriodSeconds` — with the defaults above in code; a configured figure of zero or less fails startup. Under `Testing` every figure configuration does not set is effectively no limit (a suite is one identity making every request it can); the rate-limit tests run on `RateLimitedApp`, which sets low figures in code. A refusal is 429 `tooManyRequests` with `Retry-After` (`Middleware/RateLimitRejection.cs`).

## Backend tests

xUnit v3 + `FastEndpoints.Testing`. `App : AppFixture<Program>` runs the host with environment `Testing` and is registered as an **assembly fixture** in `Tests/Meta.cs`, so it is built, migrated and seeded once for the whole run. `AppTestsBase` gives each test its own `Client` and its own DI scope — `DbContext`, `TenantContext` and `Service<T>()` all resolve from it — plus `SetAuthTokenAsync()` (defaults to the default tenant's administrator `tenantadmin`, signing in with the `Seed:TenantAdminPassword` configuration value the seeder used, exposed as `TestUsers.AdminPassword`; `SetPlatformAdminAuthTokenAsync()` signs in as the platform administrator `admin`) and `CreateAdminUserAsync`. Tests call endpoints type-safely — `Client.POSTAsync<UserCreateEndpoint, UserCreateRequest, UserCreateResponse>(request)` — assert with AwesomeAssertions, and build payloads with Bogus `Faker<T>`. Shared fixtures live in `Tests/Seeder` (`TestRoles`, `TestUsers`, `TestsDataSeeder`); reuse them instead of creating ad-hoc roles. **Test classes run in parallel**, one collection per class, so a test must not depend on global database state it did not create; a class that shares a resource with another names a `[Collection]` for itself (`Notifications`, `FileManagement`, `BootstrapTenant`, `FeatureManagement`, `Localization`, `Settings`). The test host substitutes a cheap password hasher, a mail transport that sends nothing but records each message (`RecordingEmailTransport`), a test-only probe setting, a storage wrapper that records every saved file so the run can remove what its tests left (each test deletes its own uploads with `DeleteAfterTest`), and a wrapper over the in-memory session store that a test can make unreachable for sessions or accounts it created itself (`Tests/Fakes`); `SessionOfAsync(accessToken)` reads the session a token names, since the token holds nothing but `sid`. Under `Testing`, `Program.cs` also runs no Hangfire worker and no hub backplane, logs at `Warning` and lifts the request rate limit.

## Frontend architecture

Next.js App Router under `app/[lang]/` — **every route is locale-prefixed**. There are no public pages: the dashboard is the home page (`/`). Route groups: `(auth)` (signin/signup/profile/password flows) and `(app)` (the signed-in shell — sidebar and header — around the dashboard and every other screen, adding no URL segment, so screens live at `/users`, `/tenants`, `/settings`, …). Page components are server components that resolve `params`, fetch a title via `getServerTranslation(lang, key)`, and render an interactive client component from a sibling `_components/` folder inside `PageContent`.

`proxy.ts` (Next 16's renamed middleware) does three things: locale negotiation, the report-only Content-Security-Policy (below) and auth gating — every page requires the auth cookie except the anonymous screens `anonymousUrls` in `auth-urls.ts` names (sign-in, sign-up, password recovery, email verification, ticket sign-in, `/unauthorized`); the `authUrls` registry beside it maps screens to the permissions they need. The routable locales are `i18n/config.ts`; the default locale is rewritten, the others redirected, and the locale decision itself is the pure `decideLocaleRouting` in `i18n/locale-routing.ts`. A URL with no locale gets one from `i18n/resolve-locale.ts` — the `preferred-language` cookie → the `scope-language` cookie → `Accept-Language` → the default — counting only cultures in the `scope-languages` cookie (the acting scope's enabled set), and a URL whose locale is routable but not enabled is redirected to the resolved one, so the proxy and the API always agree on the served culture.

**Content-Security-Policy, report-only.** `proxy.ts` sends `Content-Security-Policy-Report-Only` on every HTML page — a GET or HEAD for a page path that accepts `text/html` and is no RSC request or prefetch (`isHtmlDocumentRequest`); an RSC payload, a route handler, a server action, `/api` and static files get none — with a fresh nonce per response (16 random bytes, base64, `createNonce`). The policy is built in `lib/security/content-security-policy.ts`: `default-src 'self'; script-src 'self' 'nonce-…' 'strict-dynamic'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; font-src 'self' data:; connect-src 'self' wss://<host>; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'; report-uri /api/security/csp-report`. Styles allow inline because React `style` attributes, Emotion and the UI libraries insert them at run time (a nonce beside `'unsafe-inline'` would switch it off); next/font self-hosts the fonts; the hub's socket is named as `ws(s)://<host>` (the page's scheme, after `X-Forwarded-Proto`; a malformed `Host` names none) because not every browser counts a WebSocket as `'self'`; an absolute `NEXT_PUBLIC_API_URL` adds its origin and socket, and reports go to its `/security/csp-report`. Development adds `'unsafe-eval'` (React's dev build) and `ws://<host>` (`next dev`'s HMR socket, served on the same host through the dev proxy). The proxy puts the policy on the request too, with the nonce as `x-nonce`, and drops `x-nonce` and both CSP request headers from every request it passes on, so a client-sent nonce never reaches a render: Next reads the nonce from the request's `Content-Security-Policy` or `Content-Security-Policy-Report-Only` header and attaches it to its own scripts, and the root layout reads `x-nonce` with `headers()` and passes it to `ThemeScript`. **Every inline script the app renders itself takes that nonce**; a `<script type="application/ld+json">` data block is not executed, so CSP does not govern it. A nonce needs a per-request render: every page already is one, since the root layout's dictionary fetch reads the request's headers (`serverApiFetch`), so the nonce costs no static page — Next's data cache (the `revalidate`/tag-cached SEO and dictionary fetches) is unaffected; a path no route matches would get Next's prebuilt `_not-found` page, whose scripts carry no nonce, so the catch-all `app/[lang]/[...missing]/page.tsx` calls `notFound()` and the 404 renders per request through `[lang]/not-found.tsx` (any more specific route wins over it; the auth redirect for an unknown path is the proxy's, unchanged). `notFound()` answers 404 only while nothing above the page has started the response, so **no Suspense boundary may sit above a page**: none in the root layout or `ProviderComponent`, and no `loading.tsx` on `[lang]` — a loading state belongs to a segment below the root (`(app)/loading.tsx`, `(auth)/loading.tsx`). `App` holds every screen behind its account-info loader on the server, which would keep the catch-all from rendering at all, so it renders an unmatched path's view at once and skips its guards there (`isUnmatchedRouteSegment` in `lib/utils/unmatched-route.ts`; its test keeps every screen in a route group, since a folder straight under `app/[lang]` would be taken for the catch-all). On a host that names neither the platform nor a tenant, the root layout renders `UnknownHost` (or `TenantNotFound`) in place of every route. Such a host answers 200 on every path, a missing one included, so check a 404 on a host the API recognises (`app.localhost:3000`, `default.localhost:3000` locally), not on `next start`'s own port. Otherwise every 404 ships as a 200 with `noindex` (a soft 404). Next answers such a 404 with its error-recovery document (`<html id="__next_error__">`), with the nonce on every script, and the not-found view renders once the client hydrates. A path the proxy's matcher skips (static files) gets no policy at all, so `_not-found` there raises no report. Reports go to the API's anonymous `POST /security/csp-report`, which logs them at Warning and stores nothing. Enforcing the policy is a later change, once reports are clean: the header's name changes, not the policy. `next.config.js` also sets `poweredByHeader: false`; the other security headers come from Caddy.

**Skip link.** The first focusable element of the `(app)` shell is `SkipLink` (`app/[lang]/_components/skip-link.tsx`), hidden until focused, which jumps past the sidebar and header to the shell's `<main id="content" tabIndex={-1}>` (`MainContent`). A new shell renders it first and puts `MAIN_CONTENT_ID` on its own `<main>`.

**Error screens.** A page that throws is caught by the nearest `error.tsx`: `(app)/error.tsx` inside the shell, so the sidebar and header stay, and `[lang]/error.tsx` everywhere else. They all render `ErrorScreen` (`app/[lang]/_components/error-screen.tsx`), whose "Try again" calls Next's `retry`, which refetches from the server, and which shows the error's digest for support and never its message, name or stack. `app/global-error.tsx` replaces the whole document when the root layout fails, so it uses no provider, dictionary, API call or shared stylesheet, its text is fixed English, and its colours follow the system's preference. A new shell gets its own `error.tsx`.

**Translations come from the API** (see **Localization** above). `getDictionary` in `i18n/server.ts` is a `cache()`d server fetch of `GET /localization/resources/{culture}` that forwards the request's cookies, so tenant and platform overrides resolve for the caller; when the API cannot be reached it falls back to an empty dictionary. A missing key translates to `''`, so **every translator call carries its English default after `||`** — `t('common.save') || 'Save'`, `(await getServerTranslation(lang, 'brand.name')) || 'Easy For Net'`, a key known only at run time `|| humanizeKey(value)` — and that default is what renders when the API is down; `i18n/default-texts.test.ts` fails when a literal-key call has no default or a plain-string default differs from `en.json`. It loads `next/headers` lazily so the `@/i18n` barrel stays safe for client components. Import every translator from `@/i18n`, never from a subpath. In development (`NODE_ENV === 'development'`) the root layout also mounts `TranslationReloader` (`components/layouts/translation-reloader.tsx`, decisions in `i18n/translation-reload.ts`): it listens to that stream through the same-origin `/api` and calls `router.refresh()` when the version changes, so an open page re-renders with the new strings and keeps its client state; it reconnects after an error or a 404 (the API restarting) with a 1→30 s backoff, and closes its stream while the tab is hidden. The root layout hands the whole response — served `culture`, `defaultCulture`, enabled `languages`, flat `resources` (`i18n/translate.ts` looks keys up and interpolates `${name}`) — to `TranslationProvider`; the language dropdown lists those languages and RTL follows the served language's `isRtl`. `LocaleGuard` (`components/layouts/locale-guard.tsx`, decision in `i18n/locale-guard.ts`) navigates to the served culture when the URL's locale is not enabled, or to the scope's default when the visitor has no `preferred-language` cookie, only ever targets a culture that is enabled and routable, keeps the `scope-language` (default) and `scope-languages` (enabled set) cookies in step, and clears a `preferred-language` cookie naming a culture the scope does not enable. `i18n/locale-routing-loop.test.ts` replays proxy → API → guard hops over a matrix of scopes and visitors and fails if any combination does not settle. Sign-in calls `router.refresh()` so the layout re-fetches for the scope it entered; changing tenant is never done in place — it is navigating to that tenant's address (see below). Overrides and language settings are edited on `app/[lang]/(app)/localization`.

**Data layer is RTK Query.** `store/api/_app-api.ts` defines the single `appApi` with a `baseQueryWithReauth` that serializes refresh attempts through an `async-mutex` and signs the user out (redirecting to `/signin?redirect=…`) when refresh fails. Feature APIs live in `store/api/<feature>/<area>/{<area>-api.ts,<area>-dtos.ts}` and attach via `appApi.enhanceEndpoints({ addTagTypes: [...] }).injectEndpoints(...)` — never call `createApi` again. DTO types mirror the backend request/response classes by name.

**The browser reaches the API same-origin, at `/api`** on the web app's own host (`environment.apiUrl`; the development proxy and the production reverse proxy route `/api` and `/hubs` to the API), so the auth cookie is first-party and the API sees the visitor's host; the Next.js server's own fetches go through `serverApiFetch` (`lib/server/api-fetch.ts`) to `API_INTERNAL_URL`, forwarding the visitor's host as `X-Forwarded-Host`, and the visitor's `X-Forwarded-For` chain, so the API rate-limits per visitor rather than per web container (a fetch Next's data cache shares between visitors, `force-cache` or a `next.revalidate` other than 0, sends no address: `isSharedCachedFetch`). **The host is the tenant.** Each host keeps its own session, so the web app never switches tenant in place and calls neither `/tenants/switch` nor `/tenants/exit` (`store/tenant-cache.test.ts` fails if it does): the sign-in page has no tenant field and names the tenant from `GET /tenants/host` (fetched on the server by `lib/server/host-tenant.ts`, with a "tenant not found" state linking to `platformUrl` for an unknown host), and another tenant is a plain link — opening in a new tab, through `TenantLink` — to the `url` `GET /account/get-info` reports for each tenant, or to its `platformUrl`; the user menu, `/select-tenant` and the tenants table's open action all list them that way. Never build a tenant address from a domain written in the web app: the only other source is `tenantUrlTemplate` from `GET /tenants/host`, which sign-up uses to preview a new tenant's address and link to its sign-in page (`lib/utils/tenant-url.ts`). Sign-up is offered on the platform host; a tenant host links to the platform's.

Client permission checks use the `Allow` map in `allow.ts`, kept in sync with the backend constants. Shared pieces: `components/{custom,ui,layouts,notifications}`, `hooks/` (`use-table-url-state`, `use-localized-router`, `use-debounce`, `use-notification-hub` — one SignalR connection to the notification hub, polling the unread count only while it is down), `lib/utils/` (API error helpers, auth helpers). Navigation and global search entries are declared in `nav-items.ts` and `searchable-items.ts`.

Adding a language means a resource file `Features/Localization/Core/Resources/<code>.json` with every English key, a `LanguageCatalog` entry, the code in `i18n/config.ts` and a flag at `public/assets/images/flags/<CODE>.svg`; `i18n/locales.test.ts` fails when `i18nConfig.locales` differs from the backend's resource files. If the project was created without multi-language support, only `en.json` is shipped, and `i18n/config.ts` lists `en` alone.

## Spec-driven development

Work is described in `specs/` and built **interactively**, in an agent session, with three
commands. The spec file holds the design and a `Status:` line (`draft` → `planned` → `building` →
`done`). Its tasks are one file each in the git-ignored `.tasks/`:
- `doing/<spec>/<NN>-<slug>.md` while planned;
- `done/<spec>/` once committed;
- `failed/<spec>/` when a build stopped on it, with a `## Failure` section saying why.

Nothing builds a spec on its own. `specs/README.md` says what makes a spec work and shows the task-file
shape, and `specs/TEMPLATE.md` is a worked example. The commands read diffs and commit, so the project
must be a git repository; it is created as one with a first commit, and when git was missing then, run
`git init` and make that first commit before building a spec.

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
  <!-- efn:harness:any:start -->
  A subagent in another harness runs on that harness's own default model.
  <!-- efn:harness:any:end -->
- **Guards run in every permission mode, in every harness.** Claude Code runs them through the hooks
  in `.claude/settings.json`.
  <!-- efn:harness:codex:start -->
  Codex runs them through `.codex/hooks.json` once the project is trusted and its hooks are reviewed
  in `/hooks`; it reads files through the shell, which the shell guard covers.
  <!-- efn:harness:codex:end -->
  <!-- efn:harness:opencode:start -->
  OpenCode runs them through the project plugin `.opencode/plugins/efn-guards.js`.
  <!-- efn:harness:opencode:end -->
  They refuse the following, and you never attempt any of it; a neighbouring command they
  allow (`cat .env.example`, `git push -u origin feat/x`) is fine to run, so do not refuse it on a guess:
  - reading or writing `.env*` and the per-environment `appsettings.*.json`
  - edits to build output
  - `dotnet ef database drop` and destructive SQL
  - `git reset --hard` and its equivalents (`checkout -- .`, `restore .`, `stash clear`, `branch -D`)
  - `git add -A` and force-pushes
  - pushes to a protected branch (and, in `team`, a commit on the base branch)
  - every merge route
  - the VPS deploy (`pnpm deploy:vps`, through `hooks.deniedCommands`)

  In Claude Code these apply to the Bash and PowerShell tools alike, with git's global options
  (`git -C …`) seen through, and its Read and Grep tools are also refused the secret files. `pnpm test:hooks` holds a block
  case and a neighbouring allow case for each rule; add both when you add a rule.
- **Records.** A task's commit is its record.
  `.claude/memory/lessons/` is what earlier work learned the hard way; read the relevant one before an
  unfamiliar change. A lesson names no task, since the task that taught it means nothing to the
  unrelated ones that read it. `.agent-runs/` (git-ignored) holds the records `serve-api`, `stack` and
  `pnpm dev` keep about the processes they start.

## Task guides

`.claude/skills/` holds step-by-step guides for the recurring tasks in this codebase. Consult the matching one before writing code so new work follows the same shape as the existing features.

- Cross-cutting: `coding-conventions`
- API: `backend-feature`, `backend-endpoint`, `backend-entity`, `backend-tests`, `multi-tenancy`, `permissions`, `feature-management`, `settings`, `background-jobs`, `file-storage`, `notifications`
- Web: `rtk-query-api`, `frontend-page`, `frontend-crud`, `ui-component`, `redux-state`, `localization`, `frontend-tests`
- Spanning both: `api-error-handling`
- Committing: `commit` — stages deliberately and commits as the configured git user, with no co-author or attribution trailer
- Process: spec-driven development — `specs/README.md`, the `.claude/commands` (`/spec`, `/spec-plan`, `/spec-build`, `/orient`, `/feature`, `/fix`, `/check`, `/verify`, `/ship`, `/review-diff`, `/trace`, `/pr-msg`), and the agents in `.claude/agents`
