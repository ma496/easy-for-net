---
name: template-maintenance
description: Work on the EasyForNet template repository itself — how src/ and the coding agents' setup ship to generated projects, the dotnet efn CLI in tool/, the copy and rewrite rules, locale filtering, the version/tag coupling, testing the generator locally, and the publish flow. Use when changing the generator, adding root-level files or anything under .agents, or releasing a new version.
---

# Maintaining the template and the CLI

This repository holds two coupled deliverables:

- `src/<template>/` — the templates, each an API (`backend/{Source,Tests}`) and a web app
  (`frontend/web`), listed in `Generator/ProjectTemplate.cs`: `src/multi-tenant` (the default — the
  SaaS with tenants, editions and feature management) and `src/user-facing` (a single-tenant site:
  public SEO pages at `/`, administration at `/admin`, visitor accounts). Each is a working application, but its primary job is to be copied
  into new projects, together with the agents' setup and the tooling at the root (`.agents`, `.claude`,
  `.codex`, `.opencode`, `scripts/`, `agentic.config.json`). The templates share no code — each stands alone
  when generated.
- `tool/EasyForNetTool` — the `dotnet efn` CLI, packaged as `EasyForNetTool` with command
  `dotnet-efn`. One command: `createproject` / `cp` with `-n/--name`, `-o/--output`,
  `-m/--multilanguage`, `-e/--examples`, `-t/--template` (options are defined in `ArgumentInfo.cs`,
  parsed in `Parsing/`).

## How a project is generated

Three modules in `Generator/`, each behind one call:

- `TemplateCache.GetAsync(version, url)` returns a complete template repository on disk.
- `ProjectLayout.CreateAsync(templateRepository, targetPath, options, ports)` turns one of its templates into
  every file of the project, the solution file included. It starts no process, uses no network and probes no
  port; its other inputs are the files embedded in the tool, and the random passwords and keys it makes. It
  refuses a target that exists without touching it. It claims the one it creates with a marker file
  (`ClaimFile`), so that of two runs with one target the loser is refused and deletes nothing; the marker is
  gone from a finished project. When it fails it deletes the target it claimed and throws the original error.
  The order of its steps matters and is private to it.
- `CreateProjectGenerator` is the command. It refuses an existing target before anything is fetched, picks the
  ports, calls the two above, then links the skills, makes the first commit and prints the help. Once layout
  has succeeded nothing deletes the project: a failed link or commit is a warning.

A change to what a project contains goes in `ProjectLayout`; a step that needs a process, the network or this
machine goes in the command.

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
(`ApplyOverlay`, run before the documents' rewrite). A new template is a directory under
`src/`, an entry in `ProjectTemplate.All` and in `apps`, its two embedded files in the tool's csproj,
and its projects in `EasyForNet.slnx`.

| | `multi-tenant` | `user-facing` |
| --- | --- | --- |
| Embedded files | `new-project-agents.md`, `new-project-readme.md` | `user-facing-agents.md`, `user-facing-readme.md` |
| Skills left out | `seo` | `multi-tenancy`, `feature-management` |
| Dev hosts | `app.localhost`, `default.localhost` | `localhost` |
| Example pages | `app/[lang]/(app)/ui` | `app/[lang]/admin/ui` |
| Overlay | `docs/` | `docs/`, `CODING_STANDARDS.md`, the skills describing the single-tenant app; single-domain `.env.docker.example`, `docker-compose.prod.yml`, `docker-compose.coolify.yml`, `docker/Caddyfile{,.coolify}` |

## The version ↔ tag contract

`efn cp` clones the template repo into `%LOCALAPPDATA%/EasyForNet/Templates/<tool version>` and
checks out the tag **`v{tool version}`** (the version is the `major.minor.patch` of the assembly's
informational version). A published tool version only works if a matching tag exists on GitHub.

`Generator/TemplateCache.cs` is the only code that clones and checks out. It works in a temporary sibling
folder (`tmp-<random>`) and renames it to the version, so a version folder is always complete: its
existence is the only check, the cache has no marker file, and a cached version needs neither git nor the
network. A failed clone or checkout removes the temporary folder; one left by a killed run is ignored and
safe to delete. When two runs fetch a version at once, the first to finish provides the folder. A rename
that fails for another reason, such as a virus scanner holding a file, is tried a few times. Nothing
deletes a cached version, whatever fails later.

Practical consequence: **anything you change under `src/`, `.agents`, `scripts/` or the root files
only reaches users after the next tagged release** — and the tool never reads this working tree.

## Keep the template generic

Everything copied lands in every scaffolded project. No project-specific names, no hardcoded
domains, no sample business entities. `Identity`, `Settings`, `Localization`, `FileManagement` and
`Notifications` are the baseline of both templates, plus `Tenancy` (with feature management) in
`multi-tenant` and `Seo` in `user-facing`; add to them only what every new project of that template
would want. The templates share no code, so a fix that applies to both is made in both.

## What gets copied — and what does not

`tool/EasyForNetTool/Generator/ProjectLayout.cs` copies an **explicit** list:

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
- the development ports, which the command picks and hands to layout: `DevPorts.Find(DevPorts.IsFree)` keeps 5432, 6379, 3000, 3001 and 5000 when
  nothing on the machine holds them and otherwise takes the next free port above each, never one the
  project already took; the same set goes to `WriteDockerEnvAsync` and `CustomizeAppSettingsAsync`, so
  `.env`, every connection string (PostgreSQL, Hangfire, Redis) and the `Web` origins of
  `appsettings.json` / `appsettings.Development.json` agree, and `WriteDevPortsAsync` rewrites the
  default ports in the generated `AGENTS.md`, `README.md`, `docs/`, web `.env.development` and
  `launchSettings.json`
- root files `.editorconfig`, `.gitignore`, `.gitattributes`, `global.json`, `package.json`,
  `agentic.config.json`, `docker-compose.yml`, `docker-compose.prod.yml`, `docker-compose.coolify.yml`
  (what `pnpm deploy:vps` points Coolify at), `.env.docker.example`, `.mcp.json`,
  `CODING_STANDARDS.md`, `skills-lock.json`, `.envrc` (direnv: exports the chosen GitHub account's token as `GH_TOKEN`) (`CopyFiles` throws if one is missing)
- `.github/workflows/ci.yml` and `audit.yml`, as they are: neither names a template path.
  `CopyWorkflows` lists them by name, so `template.yml`, `publish.yml`, and any new workflow not added there, stay here.
  `.github/dependabot.yml` is written from the embedded `project-dependabot.yml`
  (`ProjectTemplate.DependabotResource`), which names the generated layout's directories, so a change to
  this repository's own `dependabot.yml` is made there too. Nothing else under `.github` ships
- directories `.config`, `.vscode`, `docker`, `scripts` (whole), and the agents' setup
  (`CopyAgentLayer`): `.agents`, `.claude`, `.codex`, `.opencode`, `opencode.json` and `docs/agents`,
  minus any directory named `new-project` or `template-maintenance` and the template's `ExcludedSkills`
  (`AgentLayerExclusions`). `CopyDirectory` never follows a link, so `.claude/skills` is not copied:
  the command's `LinkSkillsAsync` makes the project's own
- `AGENTS.md` and `README.md`, written from the template's embedded resources
  (`ProjectTemplate.AgentsResource` / `ReadmeResource`: `new-project-agents.md` and
  `new-project-readme.md` for multi-tenant, `user-facing-agents.md` and `user-facing-readme.md` for
  user-facing, all in `tool/EasyForNetTool/`; `{{Name}}` / `{{name}}` replaced with the project name),
  and `CLAUDE.md` from the shared `project-claude.md` (`ProjectTemplate.ClaudeResource`), which only imports
  `AGENTS.md`
- the template's `overlay/`, applied over the copied root files, and `apps` in `agentic.config.json`
  rewritten to the single generated entry (`WriteAppsAsync`)

Not copied: this repository's `README.md`, `LICENSE`, `EasyForNet.slnx` (`WriteSolutionAsync` writes a new
`<Name>.slnx` as text: every `.csproj` under `src/backend`, each in the solution folder of its directory),
`publish-package.sh`, `tool/`, and this
repository's own `docs/` other than `docs/agents` (lessons, build records) and `.scratch/`.

Last, the command runs `git init`, `git add .` and `git commit -m "Initial project"` in the new
project, since the workflow skills commit and review diffs; no git, or a refused commit (no
`user.name`), is reported and generation still succeeds.

**A new root-level file or directory reaches generated projects only if it is added to that list.**
A new file under `scripts/` or `docs/agents/` ships automatically; another under the root `docs/` does not.

**Inside `.agents`, `.claude`, `.codex` and `.opencode` the rule inverts.** `CopyDirectory` excludes by
directory *name* at any depth, so a new skill ships with no generator change. To keep one template-only,
add its directory name to `AgentLayerExclusions` (and pick a name no shipped directory uses).

## The coding agents' setup

Claude Code, Codex and OpenCode share `AGENTS.md`, `.agents/skills` and `scripts/guard.mjs`. Nothing is
generated from anything else. Claude Code reads skills only from `.claude/skills`, a git-ignored link that
`scripts/link-skills.mjs` makes on each machine.

Each agent's own configuration is written by hand, in its own format: `.claude/settings.json`,
`.codex/{config.toml,hooks.json}`, and `opencode.json` with `.opencode/plugins/guard.js`. A change to the MCP
servers or their denied tools is made in all three; `scripts/tests/agent-setup.test.mjs` fails when they
differ.

The skills listed in `skills-lock.json` come from `mattpocock/skills`. Do not edit those: `npx skills update`
overwrites them. The others are this repository's. A skill only the user may start says so twice, for
Claude Code and OpenCode in its frontmatter (`disable-model-invocation: true`) and for Codex in
`agents/openai.yaml` (`allow_implicit_invocation: false`); the same test holds the two together.

`ProjectLayoutTests` runs those tests in a project laid out from each template.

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
  (`ProjectLayout.LocalAdminPassword`) into `Seed.PlatformAdminPassword` /
  `Seed.TenantAdminPassword` of all three files. Only the root `.env`'s `SEED_ADMIN_PASSWORD`, which the
  production stacks seed with, is random. These are JSON-path
  updates, so renaming or moving those keys in `appsettings.json` must be mirrored in the generator.
- `name` in the web `package.json` (`pnpm-lock.yaml` names no package), the root `package.json`, and
  `project.name` in `agentic.config.json` become the kebab-case name.
- The display name (`ReplaceDisplayNameAsync`): `Easy\s+For\s+Net` in every `.json`, `.ts` and `.tsx`
  under the web app, in the API's shipped translation resources
  (`Features/Localization/Core/Resources/*.json`), in every `.cs` under the backend (the user-facing
  `SeoSettings` defaults and the tests that expect them) and in the markdown under `docs` becomes the name in title
  case, an acronym kept whole (`CRMApp` is `CRM App`, in the folder `crm-app`).
- `AGENTS.md`, `CODING_STANDARDS.md` and the markdown under `docs` and `.agents` (`RewriteAgentDocsAsync`):
  `Backend.` before a word → `<Name>.`, so `Backend.csproj` too, and `EasyForNet.slnx` → `<Name>.slnx`. Keep
  namespace references there `Backend.`-qualified so the rewrite catches them.

Everything else is byte-for-byte: the other files under `.agents`, `.claude`, `.codex` and `.opencode`,
`scripts/`, and `agentic.config.json` beyond the keys above. Keep namespaces, the solution file name and project file
names out of them — they address the solution by globbing the root `*.slnx` and the API by directory
(`src/backend/Source`, `src/backend/Tests`).

## Locale filtering

Translations ship as the API's resource files, so without multi-language the generator
(`KeepOnlyEnglishAsync`) deletes every `.json` but `en.json` from the generated
`src/backend/Source/Features/Localization/Core/Resources`, and rewrites `locales: [...]` in the web app's
`i18n/config.ts` to English only. It holds no list of the others, so adding or removing a shipped language
needs no change there. When that literal is not found, because the file moved or its shape changed, generation
fails with a message naming the file: change `_webLocales` in `ProjectLayout.cs` with it.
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
  line. Today they mark, in both templates, the nav group and its icon import (`nav-items.ts`), the
  search entries (`searchable-items.ts`) and the example screens that need no permission of their own
  (`screen-declarations.test.ts`), and in the multi-tenant template also the `/ui` platform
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
`ProjectLayout.LocalAdminPassword` into the `Seed.PlatformAdminPassword` /
`Seed.TenantAdminPassword` keys of all three appsettings files, and `JsonPropertyUpdater` skips a key
the file does not have — so the user-facing `Seed:AdminPassword` keeps the `Admin#123` its
`appsettings.json` ships with, and renaming a `Seed` key in either template must be mirrored in the
generator. `SeedSetting.LocalPassword` is the value startup refuses outside Development/Testing. Tests
sign in with these through `TestUsers.AdminPassword` (and `PlatformAdminPassword` in multi-tenant),
and `new-project`, `AGENTS.md`, both templates' embedded `AGENTS.md`/`README.md` and the root READMEs
document them, with the sign-in hosts, for browser testing. Change them in all places together.

## Documentation that ships

Each template's documents exist once, in the form a generated project gets them (`src/backend`, not
`src/<template>/backend`), under `src/<template>/overlay/docs/`: `architecture/backend.md`,
`architecture/frontend.md` and `development.md`. This repository's `AGENTS.md` points there. The templates
share no text, so an architecture change that reaches both is written in both, as is one to a skill or to
`CODING_STANDARDS.md` that the user-facing overlay replaces.

A generated `AGENTS.md` is embedded in the tool: `tool/EasyForNetTool/new-project-agents.md` (multi-tenant)
and `user-facing-agents.md`. Every agent loads it in every session, so keep it short and point to `docs/` for
the rest. Keep all of them purely
operational: no provenance or origin statements. The embedded files are compiled into the tool, so a
change to one ships with the next package, not the next tag alone.

## Commands

```sh
dotnet test --project tool/EasyForNetTool.Tests/EasyForNetTool.Tests.csproj
dotnet build EasyForNet.slnx
pnpm gate                            # also runs every tool/*.Tests project it finds
./publish-package.sh                 # interactive: version prompt, then pushes the tag publish.yml publishes to NuGet
```

The tool tests cover argument parsing, the string helpers, and the generator at two seams, layout (the
first three classes) and the cache (the last):

- **`ProjectLayoutTests`** lays out a whole project from each real template and checks rules every project
  keeps: the files it has and must not have, no template name or example marker left, the same locales in the
  API and the web app, the example pages, entries and keys exactly when asked for, the same ports everywhere,
  both projects in the solution file, and the project's own agent-setup, guard and conventions tests (skipped
  without Node). Each template is laid out with the default options, and with `-m true -e true` on ports that
  are not the defaults; the user-facing one of those is named `true`, a name JSON could take for a boolean.
  `LaidOutProjects` makes each layout once and shares it: to test another combination, add an entry to its
  `_layouts` and every rule runs over it, but each costs seconds, so change an existing one where that proves
  as much. The source is this working tree as Git lists it (`WorkingTree`), so uncommitted
  template edits are tested and ignored files, which hold secrets, are never read. A name that must stay
  goes in `_nameExceptions`, with the exact text allowed.
- **`SingleLanguageLayoutTests`** lays out a changed copy of a template, without most of its C# to be quick: a
  locale the generator has never heard of is removed, and a missing web locale list fails.
- **`LocalFilesLayoutTests`** lays out a copy, as quick, that has the `.claude/skills` link and a `.gitkeep`, which
  the working tree as Git lists it never does: neither reaches the project.
- **`TemplateCacheTests`** runs the cache against a small local git repository, without the network.

The tests of single rewrites (`CustomizeAppSettingsAsync`, `WriteDockerEnvAsync`, `StripExampleRegionsAsync`,
`RemoveExampleResourceKeysAsync`, `NamespaceRewriter`, the overlay, `apps`) hold the cases the real templates do
not contain. The command has no unit test, since it runs `git` and `node`: the `template.yml` workflow runs it on
every pull request and on `main`.

`pnpm gate --changed` runs the tool tests for a change to any path layout reads (`LAYOUT` in
`scripts/gate.mjs`), including ones no other step watches, such as `.gitignore` and `.vscode/`. A root path added
to the copy list is added there and to `scripts/tests/gate-scope.test.mjs` too.

### Testing the generator in CI

`.github/workflows/template.yml` does what the next section does by hand, for each template: it seeds
the cache for 0.0.0 from the commit under test, runs the command with the default options, checks the
project's first commit, builds it from the solution file layout wrote, adds the `Initial` migration, runs the backend tests against the
PostgreSQL of the project's own `docker-compose.yml`, and type-checks and builds the web app. A new
template joins its matrix (`TemplateWorkflowTests` fails until it does). It does not lint, run the web or
engine tests, or start the apps: check those by hand when a change reaches them. It does not try `-m` or `-e`
either: the tool tests check the files those options produce, but nothing builds such a project, so build one by
hand when a change reaches the example pages or the locales.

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

1. Refuses a dirty working tree, any branch but `main`, or a `main` that is behind `origin/main` (it fetches first).
2. Proposes the latest tag's patch + 1 as the version (override at the prompt). A tag that already
   exists must point at `HEAD` with that version already in the project file (a re-run after a
   failed push); anywhere else it fails before anything runs.
3. Runs the tool tests (Release), writes the version into `<Version>` in `EasyForNetTool.csproj` —
   the version's one source, so local builds report the release they were built from — and runs
   `dotnet pack`.
4. Asks for confirmation; declining restores the project file and stops before anything is
   committed or tagged.
5. Commits the project file as `Bump version to $VERSION`, tags that commit `v$VERSION`, and pushes
   `main` and the tag to `origin` together (`git push --atomic`).

The pushed tag starts `.github/workflows/publish.yml`, which waits for the approval of the `nuget`
environment's reviewer, checks that the tag is on `main` and matches `<Version>`, runs the tool tests, packs and pushes to
nuget.org. It stores no API key: `NuGet/login` trades the job's GitHub identity for a short-lived one
through a Trusted Publishing policy on nuget.org, which names the repository (`ma496/easy-for-net`),
the workflow file and the environment, so renaming any of them means changing the policy too. The
nuget.org profile name is the `nuget` environment's secret `NUGET_USER`. When a run fails for a passing reason,
re-run it; when the code needs a fix, release a new version and never move the tag.

The commit and tag are pushed before the package so that no published version lacks its template.
