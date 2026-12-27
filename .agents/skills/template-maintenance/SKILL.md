---
name: template-maintenance
description: Work on the EasyForNet template repository itself — how src/ and the agentic layer ship to generated projects, the dotnet efn CLI in tool/, the copy and rewrite rules, locale filtering, the version/tag coupling, testing the generator locally, and the publish flow. Use when changing the generator, adding root-level files or anything under .claude, or releasing a new version.
---

# Maintaining the template and the CLI

This repository holds two coupled deliverables:

- `src/<template>/` — the templates, each an API (`backend/{Source,Tests}`) and a web app
  (`frontend/web`), listed in `Generator/ProjectTemplate.cs`: `src/multi-tenant` (the default — the
  SaaS with tenants, editions and feature management) and `src/user-facing` (a single-tenant site:
  public SEO pages at `/`, administration at `/admin`, visitor accounts). Each is a working application, but its primary job is to be copied
  into new projects, together with the agentic layer at the root (`.claude`, `scripts/`,
  `agentic.config.json`, the `specs/` skeleton). The templates share no code — each stands alone
  when generated.
- `tool/EasyForNetTool` — the `dotnet efn` CLI, packaged as `EasyForNetTool` with command
  `dotnet-efn`. One command: `createproject` / `cp` with `-n/--name`, `-o/--output`,
  `-m/--multilanguage`, `-e/--examples`, `-t/--template` (options are defined in `ArgumentInfo.cs`,
  parsed in `Parsing/`).

## One layout in every generated project

A generated project is `src/backend/{Source,Tests}` + `src/frontend/web` whichever template it came
from, so everything shared at the root works unchanged in all of them. In this repository the stack
scripts find each template through `apps` in `agentic.config.json` (`selectApp`/`APPS` in
`scripts/lib/project-config.mjs`; `--app <name>` or `EFN_APP` picks one, the first is the default), and
the generator rewrites that list to the single generated entry (`WriteAppsAsync`). Path patterns in
`agentic.config.json` are written `^src/(?:[^/]+/)?backend/…` so they match both layouts.

What a template does differently from the shared root lives in `ProjectTemplate` (the skills it
leaves out, its embedded `AGENTS.md`/`README.md`, its development hosts, the seeded accounts printed
after generation, its example pages' path) and in
`src/<template>/overlay/`, whose files replace the shared root files at the same relative path
(`ApplyOverlay`, run before the `.claude` markdown rewrite). A new template is a directory under
`src/`, an entry in `ProjectTemplate.All` and in `apps`, its two embedded files in the tool's csproj,
and its projects in `EasyForNet.slnx`.

| | `multi-tenant` | `user-facing` |
| --- | --- | --- |
| Embedded files | `new-project-agents.md`, `new-project-readme.md` | `user-facing-agents.md`, `user-facing-readme.md` |
| Skills left out | `seo` | `multi-tenancy`, `feature-management` |
| Dev hosts | `app.localhost`, `default.localhost` | `localhost` |
| Example pages | `app/[lang]/(app)/ui` | `app/[lang]/admin/ui` |
| Overlay | none | `.claude` agents, commands and skills describing the single-tenant app, with their Codex and OpenCode copies; single-domain `.env.docker.example`, `docker-compose.prod.yml`, `docker-compose.coolify.yml`, `docker/Caddyfile{,.coolify}` |

## The version ↔ tag contract

`efn cp` clones the template repo into `%LOCALAPPDATA%/EasyForNet/Templates/<tool version>` and
checks out the tag **`v{tool version}`** (the version is the `major.minor.patch` of the assembly's
informational version). A published tool version only works if a matching tag exists on GitHub, and
an existing cache directory is reused without fetching.

Practical consequence: **anything you change under `src/`, `.claude`, `scripts/` or the root files
only reaches users after the next tagged release** — and the tool never reads this working tree.

## Keep the template generic

Everything copied lands in every scaffolded project. No project-specific names, no hardcoded
domains, no sample business entities. `Identity`, `Settings`, `Localization`, `FileManagement` and
`Notifications` are the baseline of both templates, plus `Tenancy` (with feature management) in
`multi-tenant` and `Seo` in `user-facing`; add to them only what every new project of that template
would want. The templates share no code, so a fix that applies to both is made in both.

## What gets copied — and what does not

`tool/EasyForNetTool/Generator/CreateProjectGenerator.cs` copies an **explicit** list:

- `src/<template>/backend` recursively to `src/backend`, excluding every directory named
  `Migrations`, and `src/<template>/frontend/web` recursively to `src/frontend/web` (whatever is on
  disk in the tagged clone — only tracked files, since it is a fresh clone)
- `appsettings.json` duplicated into `appsettings.Development.json` / `appsettings.Testing.json`
- the web app's `.env.example` copied to `src/frontend/web/.env.development`
- the root `.env` written from `.env.docker.example` (the overlay's when the template has one) by
  `WriteDockerEnvAsync`: the project's Compose project, database and Redis key prefix,
  `DOMAIN=localhost` / `PUBLIC_URL=https://app.localhost` /
  `TENANT_URL_TEMPLATE=https://{tenant}.localhost` — or, for a single-domain example (one with no
  `TENANT_URL_TEMPLATE=` line, the user-facing overlay's), `PUBLIC_URL=https://localhost` — and
  fresh random database, Redis and administrator passwords and JWT key, and `DEV_POSTGRES_PORT` /
  `DEV_REDIS_PORT` / `DEV_PROXY_PORT` / `DEV_WEB_PORT` / `DEV_API_PORT` (a key added to the example ships as it is unless it is named there)
- the development ports: `DevPorts.Find(DevPorts.IsFree)` keeps 5432, 6379, 3000, 3001 and 5000 when
  nothing on the machine holds them and otherwise takes the next free port above each, never one the
  project already took; the same set goes to `WriteDockerEnvAsync` and `CustomizeAppSettingsAsync`, so
  `.env`, every connection string (PostgreSQL, Hangfire, Redis) and the `Web` origins of
  `appsettings.json` / `appsettings.Development.json` agree, and `WriteDevPortsAsync` rewrites the
  default ports in the generated `AGENTS.md`, `CLAUDE.md`, `README.md`, web `.env.development` and
  `launchSettings.json`
- root files `.editorconfig`, `.gitignore`, `.gitattributes`, `global.json`, `package.json`,
  `agentic.config.json`, `docker-compose.yml`, `docker-compose.prod.yml`, `docker-compose.coolify.yml`
  (what `pnpm deploy:vps` points Coolify at), `.env.docker.example`, `.mcp.json`,
  `.envrc` (direnv: exports the chosen GitHub account's token as `GH_TOKEN`) (`CopyFiles` throws if one is missing)
- `.github/workflows/ci.yml` and `audit.yml`, as they are: neither names a template path.
  `CopyWorkflows` lists them by name, so `template.yml`, `publish.yml`, and any new workflow not added there, stay here.
  `.github/dependabot.yml` is written from the embedded `project-dependabot.yml`
  (`ProjectTemplate.DependabotResource`), which names the generated layout's directories, so a change to
  this repository's own `dependabot.yml` is made there too. Nothing else under `.github` ships
- directories `.config`, `.vscode`, `docker`, `scripts` (whole), and the agentic layer
  (`CopyAgentLayer`): `.claude` and the sync manifest `.agents-sync.json` always, and the copies of the
  harnesses `--harness` (`-H`) chose (`HarnessSelection`: `claude`, the default, `codex`, `opencode`
  or `all`) — `.agents` and `.codex` for Codex, `.opencode` and `opencode.json` for OpenCode — each
  minus any directory named `new-project`, `template-maintenance` or `lessons`, and the template's
  `ExcludedSkills` (`AgentLayerExclusions`); `ApplyOverlay` skips an overlay's copies of a harness
  left out, and `WriteHarnessesAsync` writes the choice into `harnesses.enabled`
- `AGENTS.md` and `README.md`, written from the template's embedded resources
  (`ProjectTemplate.AgentsResource` / `ReadmeResource`: `new-project-agents.md` and
  `new-project-readme.md` for multi-tenant, `user-facing-agents.md` and `user-facing-readme.md` for
  user-facing, all in `tool/EasyForNetTool/`; `{{Name}}` / `{{name}}` replaced with the project name),
  and `CLAUDE.md` from the shared `project-claude.md` (`ProjectTemplate.ClaudeResource`), which imports
  `AGENTS.md` and adds what only Claude Code has
- the template's `overlay/`, applied over the copied root files, and `apps` in `agentic.config.json`
  rewritten to the single generated entry (`WriteAppsAsync`); the template's `ExcludedSkills` are also
  dropped from `agentic.config.json`, and every file left out of the agentic layer from the sync
  manifest `.agents-sync.json` (`PruneSyncManifestAsync`), so the project's own
  `pnpm agents:sync --check` passes as generated
- **`specs/` as an empty skeleton** (`CopySpecsSkeleton`): `specs/README.md` and `specs/TEMPLATE.md`,
  with no `.gitkeep` anywhere. `/spec-plan` creates the git-ignored `.tasks/` (`doing/`, `done/`,
  `failed/`) when it first writes a task, and the first lesson creates `.claude/memory/lessons/`;
  `CopySpecsSkeletonTests` pins the exact file list.

Not copied: this repository's `README.md`, `LICENSE`, `EasyForNet.slnx` (a new `<Name>.slnx` is created with
`dotnet new sln -f slnx` and both `.csproj` files added), `publish-package.sh`, `tool/`, and this
repository's own specs, build records and lessons.

Last, the generator runs `git init`, `git add .` and `git commit -m "Initial project"` in the new
project, since `/spec-build` needs a repository and a clean tree; no git, or a refused commit (no
`user.name`), is reported and generation still succeeds.

**A new root-level file or directory reaches generated projects only if it is added to that list.**
A new file under `scripts/` ships automatically; one under `specs/` or `docs/` does not unless
`CopySpecsSkeleton` names it.

**Inside `.claude` the rule inverts.** `CopyDirectory` excludes by directory *name* at any depth, so
anything added under `.claude` — a new skill, agent, command or hook — ships with no generator
change. To keep something template-only, add its directory name to `AgentLayerExclusions` (and pick a
name no shipped directory uses) or put it outside `.claude`.

## The Codex and OpenCode copies

`.claude/` is the one place skills, agents and commands are edited. `pnpm agents:sync` writes their
Codex and OpenCode copies (`.agents/skills/`, `.codex/agents/`, `.opencode/agents/`,
`.opencode/commands/`), the two harnesses' configuration (`.codex/config.toml`,
`.codex/rules/project.rules`, `opencode.json`), the two hand-written harness files and the manifest `.agents-sync.json` at the root, all
committed; `pnpm agents:sync --check` is a gate step, and the path guard refuses a hand edit of a
copy. It writes a harness's files only while `harnesses.enabled` in `agentic.config.json` lists it
(here both); the manifest and Claude's denied MCP tools are written whatever is enabled, and each
command becomes a skill under `.agents/skills/` for Codex alone (OpenCode reads `.claude/skills/`
itself and has its own commands). `pnpm agents:enable` / `agents:disable` change that list and run
the sync. The generator runs no Node: it copies the committed copies of the harnesses `--harness`
chose with the same exclusions as `.claude`, prunes the manifest of the rest, and rewrites their
markdown and TOML as it rewrites `.claude`'s. `AgentLayerTests` lays out each template for every
choice (`claude`, `claude,codex`, `claude,opencode`, `all`).

A template's overlay replaces some `.claude` files, so it carries their copies too: the sync writes
them into `src/<template>/overlay/` (`.agents/skills/…`, `.codex/agents/…`, `.opencode/…`) beside their
sources, owns everything in those folders, and reports an overlay that would change anything else (a
new skill or agent, an agent's tools, the manifest), since a generated project takes that from the root.
After editing an overlay's `.claude` file, run `pnpm agents:sync` and commit both.
`AgentLayerTests` lays out each template's agentic layer as the generator does and runs the sync's
`--check` in it, so a copy that would not match fails the tool tests.

`.codex/hooks.json` and `.opencode/plugins/efn-guards.js` are hand-written, but not in place: their
sources are `scripts/agents/harness-files/codex/hooks.json` and
`scripts/agents/harness-files/opencode/plugins/efn-guards.js`, which the sync copies byte for byte.
Edit the source, then run `pnpm agents:sync`.

## What gets rewritten

- `.cs` files in `Source` and `Tests`: `NamespaceRewriter` (Roslyn) replaces the root namespace
  (`<RootNamespace>` from the `.csproj`, else the project file name) in qualified and identifier
  names, then the file is reformatted. Names are compared by prefix.
- `Backend.csproj` → `<Name>.csproj`, `Backend.Tests.csproj` → `<Name>.Tests.csproj` and the test
  project's reference to it; `Meta.cs`'s `InternalsVisibleTo`; `Program.cs`'s
  `c.Binding.ReflectionCache.AddFrom<ProjectName>` call; the namespace strings in
  `Tests/Architect/FeatureDependencyTests.cs`.
- `CustomizeAppSettingsAsync` rewrites the connection strings (`ConnectionStrings.DefaultConnection`,
  `Hangfire.Storage.ConnectionString`) to `Database=<name>` (`<name>_test` for Testing, `<name>` being the snake_case project name) — with a
  literal `{password}` in `appsettings.json` and `postgres` (the `docker-compose.yml` default) in
  Development/Testing — sets `Redis.InstanceName` to `<name>:` (`<name>_test:` for Testing), gives
  Development/Testing a GUID `Auth.Jwt.Key`, and writes the fixed local password `Admin#123`
  (`CreateProjectGenerator.LocalAdminPassword`) into `Seed.PlatformAdminPassword` /
  `Seed.TenantAdminPassword` of all three files. Only the root `.env`'s `SEED_ADMIN_PASSWORD`, which the
  production stacks seed with, is random. These are JSON-path
  updates, so renaming or moving those keys in `appsettings.json` must be mirrored in the generator.
- `name` in the web `package.json` (`pnpm-lock.yaml` names no package), the root `package.json`, and
  `project.name` in `agentic.config.json` become the kebab-case name.
- The display name (`ReplaceDisplayNameAsync`): `Easy\s+For\s+Net` in every `.json`, `.ts` and `.tsx`
  under the web app, in the API's shipped translation resources
  (`Features/Localization/Core/Resources/*.json`), in every `.cs` under the backend (the user-facing
  `SeoSettings` defaults and the tests that expect them) and in `AGENTS.md` becomes the name in title
  case, an acronym kept whole (`CRMApp` is `CRM App`, in the folder `crm-app`).
- Markdown under `.claude`, and markdown and TOML under `.agents`, `.codex` and `.opencode`
  (`RewriteAgentDocsAsync`): `Backend.` → `<Name>.` and `EasyForNet.slnx` → `<Name>.slnx`. Keep
  namespace references there `Backend.`-qualified so the rewrite catches them (a sentence ending in
  the bare word "Backend" also matches).
- The generated `AGENTS.md` and `CLAUDE.md` get **only** the `EasyForNet.slnx` rewrite (and `AGENTS.md`
  the display name), so
  `new-project-agents.md` must not name `Backend.` namespaces or `Backend.csproj`; it uses
  generic forms (`<RootNamespace>.Features.X`, `--project src/backend/Source`).

Everything else is byte-for-byte: non-markdown files under `.claude` (and other than markdown and TOML under its copies), `scripts/`,
`agentic.config.json`, `specs/`, `docs/`. Keep namespaces, the solution file name and project file
names out of them — they address the solution by globbing the root `*.slnx` and the API by directory
(`src/backend/Source`, `src/backend/Tests`).

## Locale filtering

Translations ship as the API's resource files, so without multi-language the generator deletes
`{ur,zh,ar,hi,es,fr,ru}.json` from the generated `src/backend/Source/Features/Localization/Core/Resources` and
regex-rewrites one literal to English only: `locales: [...]` in `i18n/config.ts`. Changing the shape
of that literal makes the regex miss silently (and `i18n/locales.test.ts` then fails in the generated
project); adding or removing a shipped language means updating the generator's list too.
`LanguageCatalog` is left whole — an entry with no resource file is harmless.

`-m`/`--multilanguage` takes a value: `-m true` keeps every language, `-m false` (the default) is
English-only, and anything else is refused. The option names `CreateProjectArgument.MultiLanguage`
through its `PropertyName`, since the PascalCase of the option name would not match.

## Component examples

The pages under the template's `ProjectTemplate.ExamplePagesPath` — `app/[lang]/(app)/ui/` in the
multi-tenant web app, `app/[lang]/admin/ui/` in the user-facing one — demonstrate the component kit
and ship only with `-e true`. `-e false`, the default, deletes that directory. Everything else that
exists only for those pages is found in two ways:

- **Code** sits between marker lines: `// efn:examples:start` / `// efn:examples:end` in `.ts`/`.tsx`,
  and `/* efn:examples:start */` / `/* efn:examples:end */` in `.css`. Each marker sits alone on its
  line. Today they mark, in both templates, the nav group and its icon import (`nav-items.ts`) and the
  search entries (`searchable-items.ts`), and in the multi-tenant template also the `/ui` platform
  prefix and its test case (`lib/utils/tenant-routing{,.test}.ts`).
- **Translation keys** follow a naming rule: `page.ui.*`, `navigation.components`, and every
  `navigation.ui<Name>` and `search.ui<Name>` key. `RemoveExampleResourceKeysAsync` removes them from
  every resource file, so the cultures keep one key set.

`StripExampleRegionsAsync` removes the marked regions, or with `-e true` only the marker lines, so
no marker reaches a generated project either way. An unbalanced or nested marker fails generation.

A new example page goes under that directory, names its keys by that rule, and marks anything it needs
outside the directory. A component the examples merely use (`CodeShowcase`, `DatePicker`, `TreeView`,
…) is part of the kit and is never marked.

## Migrations

`CopyDirectory(..., ["Migrations"])` skips the template's migrations on purpose — generated
projects run `dotnet ef migrations add Initial` themselves. When you change an entity here, add a
migration to this repo (so the template app still runs); new projects fold the change into their
own `Initial`. Data a migration inserts (rather than the seeder) never reaches a generated project.

## Seeded first run

`ShareData/DataSeeder` runs on every start in every environment and seeds, when absent:

- **multi-tenant:** the **Default** tenant (identifier `default`), the platform account `admin` (no
  membership) and the Default tenant's administrator `tenantadmin`, with `Seed:PlatformAdminPassword`
  and `Seed:TenantAdminPassword`;
- **user-facing:** the administrator `admin` in the `Admin` role, the `User` role sign-up assigns, and
  SEO rows for `/`, `/about` and `/contact`, with `Seed:AdminPassword`.

The password is `Admin#123` here and in every generated project: `CustomizeAppSettingsAsync` writes
`CreateProjectGenerator.LocalAdminPassword` into the `Seed.PlatformAdminPassword` /
`Seed.TenantAdminPassword` keys of all three appsettings files, and `JsonPropertyUpdater` skips a key
the file does not have — so the user-facing `Seed:AdminPassword` keeps the `Admin#123` its
`appsettings.json` ships with, and renaming a `Seed` key in either template must be mirrored in the
generator. `SeedSetting.LocalPassword` is the value startup refuses outside Development/Testing. Tests
sign in with these through `TestUsers.AdminPassword` (and `PlatformAdminPassword` in multi-tenant),
and `new-project`, `AGENTS.md`, both templates' embedded `AGENTS.md`/`README.md` and the root READMEs
document them, with the sign-in hosts, for browser testing. Change them in all places together.

## Documentation that ships

The architecture is described in this repo's `docs/architecture/backend.md` and `frontend.md` (the
multi-tenant template; the root `AGENTS.md` keeps a digest of the rules that always hold) and in each
template's embedded `AGENTS.md` — `tool/EasyForNetTool/new-project-agents.md` (multi-tenant) and
`user-facing-agents.md` (user-facing) — plus the skills under `.claude/skills` and the user-facing
overlay's `.claude` files. What only Claude Code has is in `CLAUDE.md`, which imports `AGENTS.md`;
a generated project's is the shared `project-claude.md`. **Any architecture change written into `docs/architecture/` (or the root `AGENTS.md` digest) must also be written
into `new-project-agents.md`, and into `user-facing-agents.md` when the user-facing template has the
same code** — they are separate files, and nothing copies one into another. The same holds for a
shared skill or agent that the user-facing overlay replaces: change both copies. The embedded files
differ from this repo's guides on purpose in: their opening (project layout rather than this repository),
carrying the full architecture sections inline (here they live in `docs/architecture/`),
generic namespace forms, no tool commands, the git-init note for the spec commands, and no
`new-project` / `template-maintenance` entries. Their Codex and OpenCode
passages sit in `<!-- efn:harness:codex|opencode|any|none:start|end -->` regions (`any`: either
harness on; `none`: Claude Code alone), which the generator keeps or drops for the harnesses chosen
(`ApplyHarnessRegions`, which throws on a malformed one; `HarnessRegionsTests`); a new passage about
one harness goes in its region, and each README's "Turning Codex or OpenCode on or off" section stays
unmarked. Keep all of them purely
operational: no provenance or origin statements. The embedded files are compiled into the tool, so a
change to one ships with the next package, not the next tag alone.

## Commands

```sh
dotnet test --project tool/EasyForNetTool.Tests/EasyForNetTool.Tests.csproj
dotnet build EasyForNet.slnx
pnpm gate                            # also runs every tool/*.Tests project it finds
./publish-package.sh                 # interactive: version prompt, then pushes the tag publish.yml publishes to NuGet
```

The tool tests cover argument parsing, string helpers, `Helpers`, `NamespaceRewriter`, and the
generator's file rewrites (`CustomizeAppSettingsAsync`, `WriteDockerEnvAsync`,
`StripExampleRegionsAsync`, `RemoveExampleResourceKeysAsync`, `ReplaceDisplayNameAsync`); `Generate` itself has no unit test (it shells out to `git`
and `dotnet`): the `template.yml` workflow runs it on every pull request and on `main`.

### Testing the generator in CI

`.github/workflows/template.yml` does what the next section does by hand, for each template: it seeds
the cache for 0.0.0 from the commit under test, generates a project with the default options, checks its
first commit, builds the solution, adds the `Initial` migration, runs the backend tests against the
PostgreSQL of the project's own `docker-compose.yml`, and type-checks and builds the web app. A new
template joins its matrix (`CopyWorkflowsTests` fails until it does). It does not lint, run the web or
engine tests, start the apps, or try `-m`, `-e` or `-H`: check those by hand when a change reaches them.

### Testing the generator locally

The tool always copies from the cache for its version, never from this working tree. To run a
change end to end, commit it on a branch, then seed a cache for a version that has no tag (on Linux
the cache is under `~/.local/share` instead of `$LOCALAPPDATA`):

```sh
rm -rf "$LOCALAPPDATA/EasyForNet/Templates/0.0.0"
git clone . "$LOCALAPPDATA/EasyForNet/Templates/0.0.0"
git -C "$LOCALAPPDATA/EasyForNet/Templates/0.0.0" checkout <your-branch>
dotnet run --project tool/EasyForNetTool --framework net11.0 --property:Version=0.0.0 -- cp -n scratch-app -o <scratch dir>
dotnet run --project tool/EasyForNetTool --framework net11.0 --property:Version=0.0.0 -- cp -n scratch-site -t user-facing -o <scratch dir>
```

Then, for each template the change reaches, build the generated solution, add the `Initial`
migration, and start both apps before publishing.

## Publishing

`publish-package.sh`, from the repository root:

1. Refuses a dirty working tree or a detached `HEAD`.
2. Proposes the latest tag's patch + 1 as the version (override at the prompt). A tag that already
   exists must point at `HEAD` with that version already in the project file (a re-run after a
   failed push); anywhere else it fails before anything runs.
3. Runs the tool tests (Release), writes the version into `<Version>` in `EasyForNetTool.csproj` —
   the version's one source, so local builds report the release they were built from — and runs
   `dotnet pack`.
4. Asks for confirmation; declining restores the project file and stops before anything is
   committed or tagged.
5. Commits the project file as `Bump version to $VERSION`, tags that commit `v$VERSION`, and pushes
   the branch and the tag to `origin` together (`git push --atomic`).

The pushed tag starts `.github/workflows/publish.yml`, which waits for the approval of the `nuget`
environment's reviewer, checks the tag against `<Version>`, runs the tool tests, packs and pushes to
nuget.org. It stores no API key: `NuGet/login` trades the job's GitHub identity for a short-lived one
through a Trusted Publishing policy on nuget.org, which names the repository (`ma496/easy-for-net`),
the workflow file and the environment, so renaming any of them means changing the policy too. The
nuget.org profile name is the `nuget` environment's secret `NUGET_USER`. When a run fails for a passing reason,
re-run it; when the code needs a fix, release a new version and never move the tag.

The commit and tag are pushed before the package so that no published version lacks its template.
