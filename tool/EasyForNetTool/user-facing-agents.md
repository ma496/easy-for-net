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
- `src/frontend/web` — Next.js 16 App Router frontend (React 19, Redux Toolkit Query, Tailwind): a public, server-rendered site at `/`, the visitor's account screens, and an admin area at `/admin`.

## Commands

Backend:

```sh
dotnet tool restore                 # restores dotnet-ef pinned in .config/dotnet-tools.json
dotnet build EasyForNet.slnx
dotnet ef migrations add <Name> --project src/backend/Source
dotnet ef database update --project src/backend/Source
dotnet run --project src/backend/Source   # needs PostgreSQL and Redis (ConnectionStrings:Redis)
pnpm dev                                 # ports: DEV_PROXY_PORT / DEV_WEB_PORT / DEV_API_PORT in the root .env; a port something else holds is refused with a free one to move to
pnpm dev                                 # from the repository root: the whole app — PostgreSQL + Redis (Docker), the API on :5000, then the web app (next dev on :3001) behind the dev proxy on :3000 once the API's /health answers; open http://localhost:3000 (the public site) and http://localhost:3000/admin. The API runs under `dotnet watch`: an edit hot reload can apply reaches it at once, and one it cannot apply — or one to code that runs only at startup (a feature's `AddServices`, an endpoint's `Configure`, a validator; `HotReload/StartupCodeReloadHandler.cs` names the types the host builds once at startup) — restarts it by itself (scripts/dev.mjs, scripts/serve-api.mjs, scripts/dev-proxy.mjs; --no-docker, --api-only, --web-only, --no-watch for a plain `dotnet run`)
pnpm stop:api                            # from the repository root: stop this checkout's running API, and the `dotnet watch` host that would start it again, before a build (it locks bin/ on Windows)
pnpm stop                                # from the repository root: stop this checkout's whole running app — `pnpm dev` (any mode), the dev proxy, `next dev`, the browser-check stack and the API with its `dotnet watch` host (scripts/stop-app.mjs)
pnpm stack up|status|down                # from the repository root: the app for a browser check — API, next dev and dev proxy, detached on free ports (scripts/stack.mjs); `down` stops it
docker compose up -d                     # from the repository root: PostgreSQL + Redis for development (docker-compose.yml)
pnpm deploy:vps --host <ip> --domain <domain> --email <email>         # deploy to a VPS through Coolify: the site at <domain> (--www also serves www.<domain>, redirecting to it; DNS: an A record for each) (scripts/deploy-vps.mjs + scripts/deploy/vps/remote.sh, docker-compose.coolify.yml); the Coolify dashboard is closed on the server and reached through the `ssh -L 8000:localhost:8000` tunnel the deploy prints, and passwords stay in root-only files under /root/.efn-deploy/ on the server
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
```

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

One account is seeded on first run. Locally (Development and Testing) it uses the password `Admin#123`:

| Account | What it is | Sign in at | Password |
|---|---|---|---|
| `admin` | the administrator (system-created, in the `Admin` role, which holds every permission) | `http://localhost:3000/admin` | `Admin#123` |

Visitors create their own accounts at `/signup`; each is given the role `General.SignupRoleName` names (`User`, seeded with no permission at all), so a signed-up visitor reaches the public site and their own account screens but not `/admin`. Sign-up is on by default (`General.IsSignupEnabled`); both are changed under Admin → Settings → General.

The password comes from `Seed:AdminPassword` in the appsettings files. It is applied only when the account is created, so changing it later in the app or in the settings won't change an existing account. Production seeds the account with the random `SEED_ADMIN_PASSWORD` from the root `.env`; never write that value anywhere. The API refuses to start on `Admin#123` outside Development/Testing.

## Backend architecture

**Vertical slices under `Features/`.** Each feature is `Features/<Feature>/{Core,Endpoints}`: `Identity`, `Settings`, `Localization`, `FileManagement`, `Notifications` and `Seo`.

- `Core` holds entities (`Core/Entities`, EF configuration in `Core/Entities/Configuration`), services, settings, and the feature's `IPermissionDefinitionProvider` (and `ISettingDefinitionProvider` when it owns a setting).
- `Endpoints/<Area>` holds one file per endpoint plus an `<Area>Group.cs` that owns the route prefix.
- `<Feature>Feature.cs` implements `IFeature.AddServices`. `Helper.AddFeatures` reflects over the assembly at startup and calls it — features are never registered by hand in `Program.cs`.

**One endpoint = one file.** `Features/Identity/Endpoints/Users/UserCreateEndpoint.cs` is the canonical shape: the `sealed class ...Endpoint : Endpoint<TReq, TRes>`, its `...Request`, a FluentValidation `...Validator : Validator<TReq>`, the `...Response`/DTOs, and the Riok.Mapperly `[Mapper] partial class ...Mapper` all live together. Types are internal where possible; `Meta.cs` grants `InternalsVisibleTo` to the test project so tests can reference them. Contracts several endpoints of one area share sit in one `<Area>Contracts.cs` (`Features/Seo/Endpoints/Pages/SeoPageContracts.cs`).

**Global usings live in `Meta.cs`** (FastEndpoints, FluentValidation, Mapperly, EF Core, the `ShareData`, `Base.Dto`, `Permissions` and `ErrorHandling` namespaces, …). Do not re-add those per file; add new project-wide ones there.

**Feature isolation is enforced by tests.** `Tests/Architect/FeatureDependencyTests` fails if a type under `<RootNamespace>.Features.X` depends on a type under `<RootNamespace>.Features.Y` unless that type is marked `[AllowOutside]`. `[NoDirectUse]` (with `[BypassNoDirectUse]` as the escape hatch) enforces consuming a class through its interface. `Tests/Architect/Features/Feature{A,B}` are fixtures that exercise the rules themselves — not real features. A slice that must react to another's event without depending on it implements the other's published handler interface (`ISettingChangedHandler`, `ISessionEndedHandler`).

**Permissions** are string constants in `Permissions/Allow.cs`, declared as a hierarchy by each feature's `IPermissionDefinitionProvider`, enforced on endpoints via `Permissions(Allow.X)`, and reconciled into the database by `ShareData/DataSeeder` on every startup (adds/renames/deletes rows, strips deleted permissions from roles, and keeps the system-created `Admin` role holding the whole catalogue). Adding a permission means: constant in `Allow.cs` → definition in the provider → mirror the constant in `src/frontend/web/allow.ts` (`allow.test.ts` pins the whole list). **Permissions are the only authorization input** — never a role name. A session's permissions are the union of what its account's roles grant (`SessionGrants`).

`Admin.Access` (declared with `Hangfire.Dashboard` by `Permissions/AdministrationPermissionsProvider.cs`) is what separates an administrator from an ordinary signed-in visitor, **on the web**: the web app opens `/admin` only to a session holding it. The API never checks it — every endpoint an admin screen calls declares its own permission (`User.View`, `Seo.Update`, …). Because sign-up is open, an endpoint with no permission is reachable by every registered visitor, which is right only for the caller's own data (profile, own notifications, own files), keyed by the session's account. Granting the signup role a permission grants it to every future visitor.

**Settings** answer a different question from permissions: not *may this caller do it* but *how does it behave here* — a typed value an administrator may change at run time. The system is the `Settings` slice (`Features/Settings`); what other slices use — `ISettingDefinitionProvider`, `SettingDefinitionContext`, `SettingDefinitionBuilder<T>`, `SecretSettingAttribute`, `ISettingProvider` and `ISettingChangedHandler` — is published with `[AllowOutside]`, and everything that resolves or stores a value stays private to it. A setting is a plain class whose read-write properties are its values and whose initializers are its code default, with a FluentValidation validator beside it; each slice registers its settings in `Core/<X>SettingsProvider.cs` (`context.Add<T>(name, validator)`), discovered by reflection. Chaining `.FromConfiguration("Section")` makes that configuration section, bound onto `new T()` once at startup, the default whenever the deployment supplies it — `EmailSettings` (`External/Email`, setting `Email`) is defaulted from the `EmailSettings` section this way. A value resolves **property by property** through two layers: the stored override (a single `SettingValue` row per setting, holding only the properties set) → the default; each property's source is `override` or `default`. A duplicate name, a class registered twice, an unbindable section or a default its own validator rejects stops startup. A `[SecretSetting]` property is a string stored encrypted with ASP.NET Data Protection, never returned by the API (only `isSet`), and — when it names the properties it is bound to — resolves to `""` wherever one of them is overridden without the secret being set too, so repointing a server does not hand it the configured password. A resolved setting carries its secrets in plaintext, so it is never returned from another endpoint, logged, put in an exception message, or passed as a job argument; a setting naming where the server connects must be validated against internal addresses. Code reads a setting through `ISettingProvider.GetAsync<T>()`, anywhere — a request, anonymous or not, or a job. `GET /settings`, `PUT /settings/{name}` and `DELETE /settings/{name}` list every declared setting with each property's source and replace or remove its override, under `Settings.View` / `Settings.Update`; after a change is saved every registered `ISettingChangedHandler` is told (`SeoCache` drops itself when `Seo` changes). `app/[lang]/admin/settings` edits them, one tab per setting it knows (`General`, `Email`, `Seo`); small cross-cutting options share the `General` setting (`GeneralSettings`: `IsEmailVerificationRequired`, `IsSignupEnabled`, `SignupRoleName`). A settings change revokes no session: what sign-in or refresh decides from one reaches a session when it is next replaced. Test classes that write a stored row share the `Settings` collection through `SettingsTestsBase`, which removes the rows after each test; a test that only needs a value for its own requests overlays it on its client (`OverlaySetting`, `AllowSignup`).

**Localization.** Translations are served by the API, not bundled with the web app. The shipped strings are nested JSON files in `Features/Localization/Core/Resources/<code>.json`, embedded in the assembly and flattened to dotted keys (`common.save`) once by `LocalizationResourceStore`; `LanguageCatalog` holds each code's display name and `isRtl`. In Development, when that folder is beside the content root, `DiskLocalizationResourceStore` reads the files from it instead and reloads them on save (debounced, swapping in a whole new snapshot; `LocalizationResourceParser` is the parsing both stores share): a translation edit is served without a rebuild or restart, a save that breaks a file keeps the last good set and logs the file, and the set of cultures stays the one the API started with, so a new language file needs a restart. The csproj marks the files `Watch="false"`, so `dotnet watch` does not restart the API for them. Production and Testing read the embedded files as before. The disk store also carries a content `Version` (SHA-256 over the snapshot, stable across restarts) that changes only when a reload changes what is served, and anonymous `GET /localization/resources/changes` streams it as server-sent events (`event: version`) on connect, after each such reload and every 20 s as a heartbeat; every caller gets the same answer, it ends with the request or the host's shutdown, it is not in the OpenAPI document, and it answers 404 wherever the disk store is not in use, so Production and the test host never serve it (`ResourceChangesEndpoint`, `LocalizationChangeStream`). On top of them sit two tables: `LocalizationText` overrides one key in one culture, and a single `LanguageSetting` row holds the enabled cultures and the default. A text resolves first answer wins: the stored override → the shipped value for the culture → the shipped English value. Languages resolve as a unit: the `LanguageSetting` row → every shipped culture enabled with no default. The culture served is the one requested if enabled, else the default, else `en`, else the first enabled. The `/localization` endpoints go through `ILocalizationService`, feature-internal like every other slice service: `GET resources/{culture}` is anonymous and answers every caller the same, and `GET/PUT/DELETE texts` and `GET/PUT/DELETE languages` edit the overrides under `Localization.View` / `Localization.Update`. Other slices use the published `ICultureCatalog` (canonical shipped cultures) and `ILanguageProvider` (the enabled set). `Tests/Features/Localization/Core/LocalizationResourceStoreTests` keeps every shipped file on English's exact key set, with no empty value, no value equal to its key, and a `LanguageCatalog` entry per file. The same resolution, through the narrow `[AllowOutside]` `IErrorMessageLocalizer`, is what puts a coded API error's message into the request's own culture — see Errors below.

**Seo.** The `Seo` slice (`Features/Seo`) holds what each public page says to search engines and social networks. A `SeoPage` (`seo.SeoPages`, soft-deleted) is keyed by a locale-free `Path` (`/`, `/about`, or a template such as `/blog/{slug}` whose whole-segment placeholders stand for any one segment) and an optional `Culture` (null for every language), with one live row per (path, culture) — a unique filtered index with nulls not distinct, answered first by `seoPageAlreadyExists`. It carries title (before the site's title template), description, keywords, canonical URL, Open Graph title/description/image (`OgImageFileId`, a stored file), Twitter card type, `NoIndex`/`NoFollow`, `IncludeInSitemap`, change frequency, priority and JSON-LD (a JSON object or array, `invalidJsonLd` otherwise). Site-wide defaults are the `Seo` setting (`SeoSettings`: site name, title template with `%s`, default description and image, Twitter handle, `SiteUrl` — empty falls back to `Web:DefaultDomain` — `AllowIndexing`, `RobotsExtra`), read through `ISeoSiteService`. Four anonymous endpoints serve the public site: `GET /seo/resolve?path=&culture=` finds the rows by exact path, else by the most specific matching template, and merges each field first answer wins from the culture's row → the culture-neutral row → the setting (`Index` false when indexing is off or the page says `NoIndex`; every URL absolute); `GET /seo/sitemap` lists each non-template path with a live row that is in the sitemap and not `noindex` (nothing when indexing is off), with the enabled cultures; `GET /seo/robots` answers the site URL, `AllowIndexing` and the extra lines; `GET /seo/images/{fileId}` streams a file only while a live page or the setting names it, and 404s anything else, so it never becomes a way to read the application's files. What resolve reads is cached in process per shipped culture (`ISeoCache`, at most 10 minutes); every page write calls `seoCache.Invalidate()`, and `SeoCache` is the `ISettingChangedHandler` that invalidates when `Seo` changes. The admin endpoints `GET/POST /seo/pages`, `GET/PUT/DELETE /seo/pages/{id}` check `Seo.View` / `Seo.Update`. `DataSeeder` inserts culture-neutral rows for `/`, `/about` and `/contact` once, never bringing back one an administrator deleted. See the `seo` skill.

**Data access.** `AppDbContext` applies entity configurations from the assembly, installs a global soft-delete query filter for `ISoftDelete`, and fills audit/normalized properties on save. List endpoints take a `ListRequestDto<TId>` and call `IQueryableExtension.Process(request)` for sorting/paging; sortable fields must be whitelisted in the request validator. A read-only query is `AsNoTracking()` and projects with `Select` to the columns it uses rather than loading entities with `Include`; every `Skip`/`Take` follows an `OrderBy` ending on a unique column (`Process` adds `Id` as tie-breaker), and in Development/Testing an unordered row limit throws (`RowLimitingOperationWithoutOrderByWarning`, configured in `Program.cs`). Every baseline row lives in `DataSeeder`, never in a migration, and each step is idempotent.

**Files.** `IFileService` (`[AllowOutside]`) records every upload as a `StoredFile`: an application file (no owner) is readable by any signed-in caller, an account-owned one (`accountOwned: true`, `OwnerUserId`) by its owner alone — so anything personal a visitor uploads is account-owned. `OpenPublicAsync(fileId)` opens a file with no check at all and is called only from an anonymous endpoint that serves files it references itself (the SEO image route). `Payload:MaximumSize` is the one upload limit. See the `file-storage` skill.

**Auth.** A `Jwt_Or_Cookie` policy scheme picks JWT bearer when an `Authorization: Bearer` header is present, cookies otherwise. **A token or auth cookie carries only who the caller is (`ClaimTypes.NameIdentifier`) and which session (`sid`)**; everything else — username, email, roles, permissions — is a `SessionRecord` in `ISessionStore` (`Features/Identity/Core/Sessions`). The store is Redis (`ConnectionStrings:Redis`, every key prefixed with `Redis:InstanceName`) in every environment but `Testing`, where one in-memory store is shared by the whole run so the tests need only PostgreSQL. Sign-in and refresh go through `ISessionIssuer`, which computes the session with `SessionGrants` and writes it to the store for `Auth:RefreshTokenValidity`; refresh deletes the session it replaces. Sign-in refuses an inactive account (`userNotActive`) and, while `General.IsEmailVerificationRequired` is on, an unverified one (`emailNotVerified`).

**The notification hub** (`/hubs/notifications`, `Features/Notifications/Core/Push`) is behind the same authentication and session validation: its upgrade request answers 401 exactly when an HTTP request with the same credential would, and 503 `sessionStoreUnavailable` when the store is down. A browser authenticates it with the auth cookie; a bearer client passes `?access_token=`, which the policy scheme and the bearer handler honour on the hub's path alone (anywhere else the parameter is ignored), and which is kept out of the logs by pinning `Microsoft.AspNetCore.Hosting.Diagnostics` to `Warning` in `Program.cs`. An upgrade whose `Origin` is neither the request's own origin (its scheme and host) nor one of the `Web` domains (the list the CORS policy allows) is refused with 403 by `NotificationHubOriginMiddleware`; one with no `Origin` (a non-browser client) is let through. It is server-to-client only and WebSockets only; a notification is addressed to one account or to every user. See the `notifications` skill.

**Every authenticated request reads its session.** `SessionAuthentication` chains `SessionPrincipalValidator` onto both handlers' events, so it runs after the token or cookie authenticates and before authorization. It loads the session `sid` names: one that is missing, expired or belongs to another account than `NameIdentifier` fails authentication and answers 401; one that stands is projected by `SessionClaims.Project` onto the request's in-memory principal as the role, `permission`, name and email claims the rest of the API reads. That projection is the only place a session becomes claims, so `Permissions(...)`, `ICurrentUserService`, the Hangfire dashboard filter and `GetInfoEndpoint` all see the stored session, never the token. A store that cannot be reached fails closed: `SessionStoreUnavailableMiddleware`, straight after `UseAuthentication()`, answers **503 `sessionStoreUnavailable`** — never 401, and never an anonymous pass. Sign-out deletes the caller's session as well as its refresh tokens, so the access token it signed out with answers 401 at once.

**An access change revokes the affected sessions at once**, through the `[AllowOutside]` `ISessionRevocationService` (`RevokeUserAsync`, `RevokeUsersAsync`, `RevokeUserExceptAsync`) — the only way another slice ends a session; nothing outside Identity touches `ISessionStore`. It runs after the change commits (it refuses to run inside an open transaction, so a rolled-back change revokes nothing) and deletes the `AuthToken` refresh rows before the store records, so the old access token answers 401 on its next request and its refresh token is refused:

| Change | Sessions ended |
|---|---|
| A user deactivated or deleted, or their password reset | every session of that user |
| A user's email change confirmed (`ConfirmEmailChangeEndpoint`) | every session of that user |
| A caller changing their own password | every session of that user but the current one |
| A user's roles changed (`UserUpdateEndpoint`) | every session of that user |
| A role's permissions replaced, or the role deleted | every session of each of its holders |

**An ended session also closes its hub connections.** Every deletion of a session record — each row above, sign-out, and the session replaced by refresh — goes through the `ISessionStore` that `PublishingSessionStore` wraps, which, once the store has deleted it, announces the ended `sid`s to every `[AllowOutside]` `ISessionEndedHandler` on every API instance: over Redis pub/sub on `ConnectionStrings:Redis` (channel prefixed with `Redis:InstanceName`) outside `Testing`, in process under it. Notifications' handler aborts every hub connection that `sid` authenticated. An announcement that fails is logged and never fails the sign-out, refresh or revocation that made it.

A new endpoint that changes what a session may do — an account's activity, credentials or roles, or a role's permissions — must revoke the same way (profile fields such as the username do not revoke, and the email changes only through `account/change-email` and its confirmation by the new address, which revokes; a session keeps the values it was created with until it is replaced), and a new point that issues a session must go through `ISessionIssuer` and call `TokenService.RecordSessionId` with the `SecurityStamp` it was authorized under. Revocation is not atomic with the change: a store outage part-way through answers 503 with the change committed and the refresh rows gone, but the store records still standing, so the old access token works again once the store is back, until `Auth:AccessTokenValidity` runs out — a 503 there does not mean the change was not applied. What revokes nothing — `DataSeeder`'s startup reconciliation, a settings change — reaches a session when it is next replaced. Refresh still re-examines the account: `TokenService.SetRenewalPrivilegesAsync` refuses a deactivated account, a refresh token issued before the account's `SecurityStamp` last changed, and (while verification is required) an unverified email. `Auth:AccessTokenValidity` bounds the access token and the auth cookie alike — the cookie is configured with `SlidingExpiration = false` so a browser goes through that refresh on the same clock as a bearer client. Sign-up (`POST /account/signup`) is open while `General.IsSignupEnabled` is on — refused otherwise with 403 `signupDisabled` before anything is looked up — and creates the account, its signup role (when a role of that name exists; otherwise no role) and, while verification is required, its verification token in one transaction, enqueuing the verification email only after the commit. Emailed links (verification, password reset) are built from `Web:DefaultDomain`. Refresh tokens, forgot-password tokens and notifications past `Notifications:RetentionDays` are cleaned by Hangfire recurring jobs registered at the end of `Program.cs`. The Hangfire dashboard (`/hangfire`) admits a session holding `Hangfire.Dashboard` (`HangfireAuthorizationFilter`).

**Errors.** Endpoints call `this.ThrowError(ErrorCodes.X)`, naming only the code — never an English message, which would drift from what `error.server.<code>` ships and would have to be kept in step across every resource file by hand. `ErrorCodes` members (`ErrorHandling/ErrorCodes.cs`) are `public static readonly ErrorCode` values, `ErrorCode` (`ErrorHandling/ErrorCode.cs`) a `readonly record struct` wrapping the code string with deliberately no implicit conversion to `string` — read `.Value` where a plain string is actually required (a `switch` case, an attribute argument, `WithErrorCode(ErrorCodes.X.Value)`). The coded overloads are extensions on `EndpointExtension`, called through the `this.` receiver: FastEndpoints' `Endpoint<TRequest,TResponse>` declares its own `ThrowError` overloads, none taking an `ErrorCode`, so `this.ThrowError(ErrorCodes.X)` binds the extension, while a bare `ThrowError(ErrorCodes.X)` never considers extensions and does not compile. The missing implicit conversion to `string` is what keeps it that way — with one, FastEndpoints' `ThrowError(string message, int? statusCode)` would become applicable and win, sending the code as the message. FastEndpoints serializes ProblemDetails with the error code included, and `ExceptionProcessor` / `ToLargePayloadProcessor` / `UnsupportedMediaTypeResponseProcessor` are wired globally in `Program.cs`. `Program.cs` also installs ASP.NET's request-localization middleware ahead of `UseFastEndpoints` — `Accept-Language` only, supported cultures the shipped resource files, default `en` — and a business error, one whose code carries an `error.server.<code>` resource key (a `ThrowError` call, a validator rule declared with `.WithErrorCode(ErrorCodes.X.Value)`, payload-too-large, the DB-error mapping, the 401/403 `AuthorizationRefusalResultHandler` answers, and the generic 500 outside Development), is served in that culture through `ErrorLocalization.LocalizeErrorAsync`, an extension over the narrow `IErrorMessageLocalizer`: `LocalizingResponseSerializer` (installed as `Serializer.ResponseSerializer`) calls it to rewrite a ProblemDetails response's `errors[].reason` (and `detail`, where it mirrors one error), while `ExceptionProcessor` and `ToLargePayloadProcessor` call it directly for the responses they build by hand. A failure resolving the message (the database being unreachable, say) is logged and answered with the shipped English text for the code, read straight off the resource store with no database involved — or, for a code with no resource key (a plain FluentValidation rule), the message as written — rather than turning a classified error into an unrelated 500. A message's `${propertyName}` is filled with that field's own localized label — a `Normalized` suffix stripped, first letter lowercased — falling back to the raw field name when no such label is shipped. A plain FluentValidation rule with no `ErrorCodes` constant behind it (`NotEmptyValidator`, …) has no resource key and is left exactly as FluentValidation wrote it; FluentValidation's own per-culture default messages are deliberately left enabled, so such a rule still varies by the ambient `CurrentUICulture` the request-localization middleware sets. `Tests/ErrorHandling/ErrorCodeCatalogTests` holds every code to a shipped English text.

**Startup guards** worth knowing before changing configuration: the JWT key, issuer and audience placeholders of `appsettings.json` (`JwtSetting.PlaceholderKey`, `PlaceholderIssuer`, `PlaceholderAudience`; the production stacks pass `JWT_ISSUER` and `JWT_AUDIENCE` from `.env`, the public URL when empty) and the local seed password `Admin#123` (`SeedSetting.LocalPassword`, in `Seed:AdminPassword`) are rejected outside Development/Testing, a missing `ConnectionStrings:Redis` is rejected outside Testing (a Redis that is configured but down does not stop startup — requests answer 503 `sessionStoreUnavailable` until it is back), `Database:ApplyMigrationsOnStartup` defaults to true only in Development/Testing, and the `Payload`/`Web`/`Auth`/`Notifications`/`Seed` options are `ValidateOnStart` (`Web:DefaultDomain` and `Web:Domains` must be absolute URLs; `Seed:AdminPassword` must be 8 to 50 characters; `Notifications:RetentionDays`, default 90, and `Notifications:MaxConnectionsPerUser`, default 20 hub connections per account per API instance, must both be greater than zero). Behind reverse proxies in other containers, `ForwardedHeaders:TrustPrivateNetworks` makes the API honour their `X-Forwarded-*` headers (`For`, `Proto` and `Host`) from proxies on private networks only (10/8, 172.16/12, 192.168/16, loopback, IPv6 ULA and link-local; only a loopback proxy, one hop, is trusted otherwise), with no forward limit, so `X-Forwarded-For` is walked back past every trusted hop (Coolify's Traefik, then Caddy) to the first public address: the visitor's, which an entry the client wrote itself cannot replace (`Middleware/ForwardedHeadersSetup.cs`). Rate limits are described under **Rate limiting** below. `DataProtection:KeysPath` persists the Data Protection key ring — which encrypts `[SecretSetting]` values — to a directory that must outlive the container; `docker-compose.prod.yml` sets both `ForwardedHeaders:TrustPrivateNetworks` and `DataProtection:KeysPath`. The notification hub scales out through a Redis backplane on `ConnectionStrings:Redis`, its channels prefixed with `Redis:InstanceName`. Under `Testing` the host additionally runs no Hangfire worker and no hub backplane (hub pushes stay in process), logs at `Warning` and applies no effective request rate limit (`Middleware/RateLimitPolicies.cs` for the limits) — defaults that live in code because `appsettings.Testing.json` is not in source control.

**Backups** (`docker/backup.Dockerfile`, `docker/backup/`): the `backup` service of both production stacks writes a `pg_dump` and tars of the uploads and the Data Protection keys into the `backups` volume every night (`BACKUP_SCHEDULE`, `BACKUP_RETENTION_DAYS`), copies each to an S3-compatible bucket when the four `BACKUP_S3_*` values are set, and restores one with `restore-backup`, which refuses a database that has tables without `--replace`. Anything new that must survive losing the server (another volume, another store) is added to `backup-now` and `restore-backup`. The restore drill is in `README.md`.

**Health endpoints** (`Middleware/HealthEndpoints.cs`, all anonymous): `/health` runs no check and keeps its old meaning — the process answers — for `pnpm dev`, the live checks and the smoke check, and in Development its body names the checkout the host runs from (`DevelopmentHealthResponse`); `/health/live` is the same answer for an orchestrator, touching no dependency; `/health/ready` runs the checks tagged `ready` — PostgreSQL (`PostgreSqlHealthCheck`, `Database.CanConnectAsync` through `AppDbContext`) and Redis (`RedisHealthCheck`, a PING over the session store's `IConnectionMultiplexer`, registered everywhere but Testing, which has no Redis) — and answers 503 when one fails, with a body of names and statuses only (`{"status":…,"checks":{"postgresql":"Healthy",…}}`): a check's description or exception can name a host or hold a connection string, so it is logged, never written. The reverse proxies route `/health` alone to the API; the `/health/*` paths are probed inside the network. In `docker-compose.prod.yml` and `docker-compose.coolify.yml` every service has a healthcheck (the API's requests `/health/ready` over bash's `/dev/tcp`, since the aspnet image has no curl or wget; the web app's fetches a static file with `node`; Caddy's asks its admin endpoint with `wget`, so an API outage never marks the proxy or the web app unhealthy and Coolify's Traefik keeps routing to them), and `depends_on: condition: service_healthy` starts them in order: postgres and redis, then the API, then the web app, then the proxy. Each service also carries a memory and a CPU limit sized to fit the 2 GB the VPS deploy requires, and a rotated `json-file` log (`max-size`/`max-file`); postgres, redis and caddy (in `docker/coolify-proxy.Dockerfile` too) are pinned by digest with the tag beside it, bumped by hand.

**Rate limiting** (`Middleware/RateLimitPolicies.cs`, registered by `AddAppRateLimiter` in `Program.cs`). Every request is counted in the global limiter, 300 a minute per `u:<userId>` for a signed-in caller or `ip:<address>` otherwise — an IPv6 address by its `/64` prefix (`ip:2001:db8:1:2::/64`), since one subscriber holds a whole `/64`, and an IPv4-mapped one as its IPv4 address (`Middleware/RateLimitPartitionKey.cs`), and an endpoint may opt into one named policy on top with `Options(x => x.RequireRateLimiting(RateLimitPolicies.X))` — ASP.NET counts both, so a policy can only be stricter than the global limit: **`auth-strict`** (10 a minute per address) on `account/token`, the refresh-token endpoint (`TokenService`, through `o.Endpoint(..., ep => ep.Options(...))`), `account/reset-password`, `account/verify-email` and `account/confirm-email-change`; **`email-send`** (10 per 15 minutes per address the request came from) on `account/forget-password`, `account/resend-verify-email` and `account/signup`, whose handlers also count the email address they mail (the new account's, for sign-up, once its username is free so a mistyped one spends nothing; the email or username named, for resend), normalized as `User` normalizes it, against `Middleware/EmailAddressRateLimiter.cs` (3 per 15 minutes per address, an injected singleton asked with `TryAcquireAsync` after validation and before any lookup that differs between a known and an unknown address, so the refusal is identical whether or not an account holds it; its buckets are partitions of one `PartitionedRateLimiter` keyed by a fixed-size SHA-256 of the address, dropped once idle past their window, so its memory stays bounded); **`upload`** (a token bucket per caller of 30, refilled one token every 2 seconds) on `files/upload`; **`public`** (600 a minute per address) on the anonymous reads the web server makes for every page, `localization/*`, `seo/resolve`, `seo/robots` and `account/signup-status` (not `seo/images/*` or `seo/sitemap`, which are costly and not fetched per page, so they stay under the global limit) — the one exception to counting both: the global limiter skips a `public` route, so an address that has spent its global allowance still gets translations and SEO data and its pages render. **`export`** (5 a minute per caller) is never opted into: the global pre-processor `Processors/ExportRateLimitProcessor.cs` counts every bound request that is an `IListRequestDto` with `All = true` (query or body alike) against a keyed singleton limiter (`RateLimitPolicies.ExportLimiterKey` — a service key, not a policy name), so every list endpoint is covered and a paged request never is. Each limiter keeps its own partitions, so keys need no policy prefix. Figures come from configuration — the global `RateLimit:PermitLimit`/`RateLimit:WindowMinutes`, a fixed-window policy `RateLimit:<Policy>:PermitLimit`/`WindowMinutes` (`AuthStrict`, `EmailSend`, `Export`, `Public`; PascalCase so the key works as an environment variable), the per-email-address count `RateLimit:EmailSend:AddressPermitLimit`/`AddressWindowMinutes`, the bucket `RateLimit:Upload:TokenLimit`/`TokensPerPeriod`/`ReplenishmentPeriodSeconds` — with the defaults above in code; a configured figure of zero or less fails startup. Under `Testing` every figure configuration does not set is effectively no limit (a suite is one identity making every request it can); the rate-limit tests run on `RateLimitedApp`, which sets low figures in code. A refusal is 429 `tooManyRequests` with `Retry-After` (`Middleware/RateLimitRejection.cs`).

## Backend tests

xUnit v3 + `FastEndpoints.Testing`. `App : AppFixture<Program>` runs the host with environment `Testing` and is registered as an **assembly fixture** in `Tests/Meta.cs`, so it is built, migrated and seeded once for the whole run. `AppTestsBase` gives each test its own `Client` and its own DI scope — `DbContext` and `Service<T>()` resolve from it — plus `SetAuthTokenAsync()` (defaults to the seeded administrator `admin`, signing in with the `Seed:AdminPassword` configuration value the seeder used, exposed as `TestUsers.AdminPassword`), `CreateAdminUserAsync`, `OverlaySetting` / `AllowSignup` / `SignupVisitorClient` (a setting value for one client's requests alone, never a stored row) and `SessionOfAsync(accessToken)`, which reads the session a token names, since the token holds nothing but `sid`. Tests call endpoints type-safely — `Client.POSTAsync<UserCreateEndpoint, UserCreateRequest, UserCreateResponse>(request)` — assert with AwesomeAssertions, and build payloads with Bogus `Faker<T>`. Shared fixtures live in `Tests/Seeder` (`TestRoles`, `TestUsers`, `TestsDataSeeder`: an administrator, a limited account and a plain account with the signup role); reuse them instead of creating ad-hoc roles. Anonymous endpoints are tested with a client that has no credentials at all (`SeoTestsBase.AnonymousClient()`). **Test classes run in parallel**, one collection per class, so a test must not depend on global database state it did not create; a class that shares a resource with another names a `[Collection]` for itself (`Notifications`, `FileManagement`, `Localization`, `Settings` — the SEO suite joins `Settings`, since the public endpoints read the `Seo` setting through one process-wide cache). The test host substitutes a cheap password hasher, a mail transport that sends nothing but records each message (`RecordingEmailTransport`), a test-only probe setting, per-client setting overlays, a storage wrapper that records every saved file so the run can remove what its tests left (each test deletes its own uploads with `DeleteAfterTest`), and a wrapper over the in-memory session store that a test can make unreachable for sessions or accounts it created itself (`Tests/Fakes`). Under `Testing`, `Program.cs` also runs no Hangfire worker and no hub backplane, logs at `Warning` and lifts the request rate limit.

## Frontend architecture

Next.js App Router under `app/[lang]/` — **every route is locale-prefixed**. Three areas:

- `(site)` — the **public site**: `/` (home), `/about`, `/contact`, under a header and footer of their own (`(site)/_components/site-header.tsx` holds the page links). Pages are server components rendered with their content in the first HTML; nothing waits on the visitor's session (the header fills in the account menu once the account info answers).
- `(account)` — the account flows, adding no URL segment: the anonymous screens (`/signin`, `/signup`, `/forget-password`, `/reset-password`, `/verify-email`, `/unauthorized`, in `AuthShell`) and the signed-in visitor's own screens under `/account` (`/account/profile`, `/account/change-password`, in `AccountShell`).
- `admin` — the **admin area** at `/admin` (dashboard at its root; `admin/(identity)/users`, `admin/(identity)/roles`, `admin/seo`, `admin/settings`, `admin/localization`, `admin/notifications`), inside the sidebar-and-header shell.

Addresses of the last two are built with `adminPath(...)` and `accountPath(...)` (`lib/paths.ts`), never written by hand. An admin or account page component is a server component that resolves `params`, fetches a title via `getServerTranslation(lang, key)`, and renders an interactive client component from a sibling `_components/` folder inside `PageContent`. The admin and account layouts export `robots: { index: false, follow: false }`.

**Who may open what** is decided in three layers. `proxy.ts` (Next 16's renamed middleware) does locale negotiation and requires the auth cookie only for `/admin` and `/account` (`isAuthRequired` in `auth-urls.ts`), redirecting to `/signin?redirect=…`; every other page is public. `authUrls` in `auth-urls.ts` maps each guarded screen to the permissions it needs — every admin entry through its `admin(...)` helper, which puts `Admin.Access` in front of the screen's own permission, and an admin path no entry names falls back to `Admin.Access` alone. `AuthGuard` (`components/layouts/auth-guard.tsx`, decision in `guard-redirect.ts`) wraps only the admin layout and the account layout: it shows the loader until the account info has answered, the service-unavailable view when the API is down, and sends a visitor without a session to sign in and one without the permissions to `/unauthorized`. The public site never renders it. After sign-in a visitor lands on their `redirect`, else `/admin` when they hold `Admin.Access`, else `/` (`resolveSigninLanding` in `lib/utils/redirect.ts`). `anonymousUrls` names the screens that only make sense without a session.

**Public pages and SEO.** A public page calls `buildMetadata(lang, path)` from its `generateMetadata` and renders `<JsonLd lang path />` (`lib/server/seo.tsx`): both read `GET /seo/resolve` once per request (`resolveSeo` is `cache()`d) and `toMetadata` (`lib/seo/metadata.ts`, pure) maps the answer onto Next's `Metadata` — an absolute title through the site's template, description, keywords, the canonical address and one hreflang alternate per served culture plus `x-default` (the default culture unprefixed), Open Graph and X cards, robots directives. When the API cannot be reached the page still renders, titled with the brand. A page never hard-codes its title or description: those are its `SeoPage` row, edited at `/admin/seo`. `app/sitemap.ts` and `app/robots.txt/route.ts` are rendered on request from `GET /seo/sitemap` and `GET /seo/robots` (`lib/seo/sitemap.ts`, `lib/seo/robots.ts`); robots always disallows `/admin`, `/account` and `/api`, and disallows everything when the API cannot be asked. The `/seo` fetches send no cookies and no forwarded host and are cached for five minutes under the `seo` tag. After an admin save that changes a public page, the screen calls `revalidatePublicCache(['seo' | 'localization'])` (`lib/revalidate-client.ts`), which posts to `app/[lang]/admin/revalidate/route.ts`; that route asks `GET /account/get-info` with the caller's cookies and clears a tag only for a caller holding its permission (`decideRevalidation` in `lib/revalidate-rule.ts`: `seo` → `Seo.Update`, `localization` → `Localization.Update`). See the `seo` skill.

**Translations come from the API** (see **Localization** above). `getDictionary` in `i18n/server.ts` is a `cache()`d server fetch of `GET /localization/resources/{culture}`: for a visitor with no session cookie it sends no cookies and is cached for five minutes under the `localization` tag (the same answer for every anonymous visitor, so public pages stay cheap), for a signed-in visitor it forwards the cookies and is never cached (`dictionaryFetchInit`); when the API cannot be reached it falls back to an empty dictionary. A missing key translates to `''`, so **every translator call carries its English default after `||`** — `t('common.save') || 'Save'`, `(await getServerTranslation(lang, 'brand.name')) || 'Easy For Net'`, a key known only at run time `|| humanizeKey(value)` — and that default is what renders when the API is down; `i18n/default-texts.test.ts` fails when a literal-key call has no default or a plain-string default differs from `en.json`. It loads `next/headers` lazily so the `@/i18n` barrel stays safe for client components. Import every translator from `@/i18n`, never from a subpath. In development (`NODE_ENV === 'development'`) the root layout also mounts `TranslationReloader` (`components/layouts/translation-reloader.tsx`, decisions in `i18n/translation-reload.ts`): it listens to that stream through the same-origin `/api` and calls `router.refresh()` when the version changes, so an open page re-renders with the new strings and keeps its client state; it reconnects after an error or a 404 (the API restarting) with a 1→30 s backoff, and closes its stream while the tab is hidden. Public page copy lives under `site.<page>.*`, admin and account copy under `page.<area>.*`. The root layout hands the whole response — served `culture`, `defaultCulture`, enabled `languages`, flat `resources` (`i18n/translate.ts` looks keys up and interpolates `${name}`) — to `TranslationProvider`; the language dropdown lists those languages and RTL follows the served language's `isRtl` from the first HTML. The routable locales are `i18n/config.ts`; the default locale is rewritten, the others redirected, and the locale decision itself is the pure `decideLocaleRouting` in `i18n/locale-routing.ts`. A URL with no locale gets one from `i18n/resolve-locale.ts` — the `preferred-language` cookie → the `scope-language` cookie (the site's default) → `Accept-Language` → the default — counting only cultures in the `scope-languages` cookie (the enabled set), and a URL whose locale is routable but not enabled is redirected to the resolved one, so the proxy and the API always agree on the served culture. `LocaleGuard` (`components/layouts/locale-guard.tsx`, decision in `i18n/locale-guard.ts`) navigates to the served culture when the URL's locale is not enabled, or to the default when the visitor has no `preferred-language` cookie, only ever targets a culture that is enabled and routable, and keeps those cookies in step. `i18n/locale-routing-loop.test.ts` replays proxy → API → guard hops over a matrix of settings and visitors and fails if any combination does not settle. Overrides and language settings are edited on `app/[lang]/admin/localization`, which revalidates the `localization` tag after each save.

**Data layer is RTK Query.** `store/api/_app-api.ts` defines the single `appApi` with a `baseQueryWithReauth` that serializes refresh attempts through an `async-mutex` and, when refresh fails, signs the user out — redirecting to `/signin?redirect=…` only from a page that requires a session (`store/signed-out-navigation.ts`); on a public page the visitor simply stays, signed out. Feature APIs live in `store/api/<feature>/<area>/{<area>-api.ts,<area>-dtos.ts}` and attach via `appApi.enhanceEndpoints({ addTagTypes: [...] }).injectEndpoints(...)` — never call `createApi` again. DTO types mirror the backend request/response classes by name. Public pages use no RTK Query: they read the API through server fetches.

**The browser reaches the API same-origin, at `/api`** (`environment.apiUrl`; the development proxy and the production reverse proxy route `/api`, `/hubs`, `/hangfire` and `/health` to the API), so the auth cookie is first-party; the Next.js server's own fetches go through `serverApiFetch` (`lib/server/api-fetch.ts`) to `API_INTERNAL_URL`, forwarding the visitor's host as `X-Forwarded-Host`, their `X-Forwarded-For` chain (so the API rate-limits per visitor rather than per web container) and their cookies only when asked (`forwardHost`, `forwardCookies`). A cached server fetch never forwards cookies, and one Next's data cache shares between visitors (`force-cache` or a `next.revalidate` other than 0, `isSharedCachedFetch`) sends no visitor address either.

Client permission checks use the `Allow` map in `allow.ts`, kept in sync with the backend constants (`isAllowed(authState, [Allow.X])`). Shared pieces: `components/{custom,ui,layouts,notifications}`, `hooks/` (`use-table-url-state`, `use-localized-router`, `use-debounce`, `use-notification-hub` — one SignalR connection to the notification hub from the admin shell's header, polling the unread count only while it is down), `lib/utils/` (API error helpers, auth helpers). The admin area's navigation and global search entries are declared in `nav-items.ts` and `searchable-items.ts`; the public site's links in its header and footer.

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
  reads it. The rest of `scripts/` is stack-agnostic, except `gate.mjs`, `serve-api.mjs`, `api-fresh.mjs`,
  `stack.mjs`, `stop-api.mjs`, `stop-app.mjs`, `pg-ready.mjs`, `redis-ready.mjs` and `smoke.mjs`, which are
  how this stack builds and runs.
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
- API: `backend-feature`, `backend-endpoint`, `backend-entity`, `backend-tests`, `permissions`, `settings`, `background-jobs`, `file-storage`, `notifications`
- Web: `rtk-query-api`, `frontend-page`, `frontend-crud`, `ui-component`, `redux-state`, `localization`, `frontend-tests`
- Spanning both: `api-error-handling`, `seo` (public pages, their metadata, the sitemap and robots)
- Committing: `commit` — stages deliberately and commits as the configured git user, with no co-author or attribution trailer
- Process: spec-driven development — `specs/README.md`, the `.claude/commands` (`/spec`, `/spec-plan`, `/spec-build`, `/orient`, `/feature`, `/fix`, `/check`, `/verify`, `/ship`, `/review-diff`, `/trace`, `/pr-msg`), and the agents in `.claude/agents`
