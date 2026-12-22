---
name: new-project
description: Scaffold a new application from one of the templates (multi-tenant SaaS, or user-facing web app with -t user-facing) with the dotnet efn CLI (efn cp -n <name>), and do the post-create setup — database password, git repository, initial migration, running the API and the web app, and signing in with the seeded accounts. Use when asked to create/start a new project, or when a freshly generated project does not build or run yet.
---

# Creating a new project with `dotnet efn`

## Install / update the tool

```sh
dotnet tool install -g EasyForNetTool      # first time
dotnet tool update -g EasyForNetTool       # later
dotnet efn --version                       # or -v
dotnet efn cp --help
```

Prerequisites: the .NET SDK pinned in `global.json` (11.0.x), **git on PATH** (the tool clones the
template), Node >= 24 with pnpm 10, a reachable PostgreSQL on `localhost:5432` (user `postgres`), and a Redis on
`localhost:6379` (`docker compose up -d` in the project root starts both, see step 4).

## Choose a template

| Template | `-t` | What it is |
| --- | --- | --- |
| Multi-tenant (the default) | `multi-tenant` | A SaaS: each tenant on its own subdomain (`<tenant>.<domain>`), a platform admin area at `app.<domain>`, editions (plans) with feature toggles and limits, memberships and seats. Sign-up creates a tenant and is off until the platform enables it. |
| User-facing | `user-facing` | A single-tenant site on one domain: public, server-rendered pages at `/` whose SEO (titles, Open Graph, JSON-LD, sitemap, robots) is edited in the app, an admin area at `/admin`, and visitor accounts at `/account`. Visitors sign up into the `User` role, on by default. No tenants, editions or feature management. |

Ask which one when the request does not make it clear: a product sold to organizations, each with its
own users, is multi-tenant; a public website or a consumer app whose visitors sign up for themselves is
user-facing. A project cannot be switched from one to the other after it is generated.

## Generate

```sh
dotnet efn cp -n my-shop                   # createproject, short form; the multi-tenant template
dotnet efn cp -n my-site -t user-facing    # the user-facing template
dotnet efn cp -n my-shop -H codex          # Claude Code and Codex (-H all: Codex and OpenCode too)
dotnet efn createproject --name my-shop --output projects --template multi-tenant
```

| Option | Meaning |
| --- | --- |
| `-n`, `--name` (required) | Letters, `-` and `_` only, at least two characters, starting and ending with a letter. Parts split on `-`/`_` are joined in PascalCase (`my-shop` → `MyShop`) for namespaces, project files and the solution; the kebab-case form (`my-shop`) names the folder and the web package. |
| `-o`, `--output` | Parent directory (relative to the current directory, or absolute). The project is created in `<output>/<kebab-name>`, which must not exist yet. Defaults to the current directory. |
| `-t`, `--template` | `multi-tenant` (the default) or `user-facing`, compared case-insensitively. Any other value is refused with the list of templates. |
| `-m`, `--multilanguage` | `true` keeps all eight locales; `false` (the default) ships English only. Any other value is refused. |
| `-H`, `--harness` | The agent harnesses the project is set up for, comma-separated: `claude` (the default), `codex`, `opencode` or `all`. Claude Code is always included. Any other value is refused with the list. A harness can be turned on later in the project with `pnpm agents:enable codex` (or `opencode`), and off with `pnpm agents:disable codex` (or `opencode`); Codex's guards then run only once the project is trusted and its hooks are turned on in `/hooks`. |
| `-e`, `--examples` | `true` keeps the UI component example pages (under `/ui` in the multi-tenant template, `/admin/ui` in the user-facing one); `false` (the default) leaves them out, with their sidebar group, search entries and translation keys. Any other value is refused. |

The tool clones `https://github.com/ma496/EasyForNet.git` into
`%LOCALAPPDATA%/EasyForNet/Templates/<tool version>` and checks out the tag `v<tool version>`, so the
template always matches the installed tool. An existing cache directory is reused without fetching;
delete it to force a fresh clone. A failed clone or checkout removes the cache it created.

What you get — the same layout whichever template you chose:

- `src/backend/{Source,Tests}` (no `Migrations`), `src/frontend/web`, and a `<Name>.slnx` with both
  backend projects added.
- `appsettings.Development.json` / `appsettings.Testing.json` copied from `appsettings.json`, and
  `src/frontend/web/.env.development` copied from `.env.example`.
- A root `.env` for `docker-compose.prod.yml` (git-ignored), written from `.env.docker.example` with the
  project's names, `DOMAIN=localhost` (with `PUBLIC_URL=https://app.localhost` and
  `TENANT_URL_TEMPLATE=https://{tenant}.localhost` for multi-tenant, `PUBLIC_URL=https://localhost` for
  user-facing) and fresh random database, Redis and administrator passwords and JWT key, plus a
  `README.md` for the project.
- A git repository holding everything generated in one commit, `Initial project` (skipped with a
  message when git is missing; when the commit is refused — no `user.name` — the repository is left
  initialized for you to commit).
- Root files `.editorconfig`, `.gitignore`, `.gitattributes`, `global.json`, `package.json` (the gate,
  verify and dev-stack scripts) and `agentic.config.json`, plus `.config` (pinned `dotnet-ef`) and `.vscode`.
- The Docker files: `docker-compose.yml` (development PostgreSQL and Redis),
  `docker-compose.prod.yml`, `docker-compose.coolify.yml`, `.env.docker.example` and `docker/` — the
  user-facing template's own single-domain versions of the last four.
- `AGENTS.md` (the guide every harness reads; `CLAUDE.md` imports it and adds what only Claude Code
  has) and the agentic layer: `.claude` (agents, commands, hooks, `settings.json`, status line,
  skills, `memory/README.md`), the sync manifest `.agents-sync.json`, and the Codex copies (`.agents`,
  `.codex`) and OpenCode copies (`.opencode`, `opencode.json`) only for the harnesses `-H` chose — the
  `AGENTS.md` and `README.md` describing those harnesses alone — all written for the chosen template: a multi-tenant project has
  no `seo` skill, a user-facing one no `multi-tenancy` or `feature-management` skill —, `scripts/`
  (gate, verify, the dev stack), and an empty `specs/` skeleton — `specs/{README,TEMPLATE}.md`
  (the git-ignored `.tasks/` and `.claude/memory/lessons/` appear when they are first written).

Namespaces, project file names, `InternalsVisibleTo`, the `ReflectionCache.AddFrom…` call, the
package names (web and root), `agentic.config.json`'s `project.name`, the app's display name, the
`.claude` markdown and its Codex and OpenCode copies are rewritten to the project name. The generator does **not** run `pnpm install`
or `dotnet ef`. It prints the seeded administrators' generated password and the next steps when done.

## Post-create setup

Run these from the new project's root.

1. **Database password.** Development and Testing connect as `postgres` / `postgres` — the
   `docker-compose.yml` default — to the databases `<name>` and `<name>_test` (the snake_case project name: `my_app` for `MyApp`); the tracked
   `appsettings.json` keeps a literal `{password}` placeholder. If the developer uses their own
   PostgreSQL, ask them to change the per-environment files themselves: the hooks refuse Claude
   reading or editing `appsettings.*.json` and `.env*`. Development and Testing already have a
   generated `Auth:Jwt:Key`.
2. **Git repository.** Already initialized with one commit. If the generator reported that the commit
   failed, finish it (`/spec-build` reads diffs and refuses a dirty tree):

   ```sh
   git add .
   git commit -m "Initial project"
   ```

3. **Initial migration.** Build first: `dotnet ef` reads project metadata without restoring, so it
   fails on a project whose packages were never restored.

   ```sh
   dotnet tool restore
   dotnet build <Name>.slnx
   dotnet ef migrations add Initial --project src/backend/Source
   ```

   Development and Testing apply migrations on startup, so `dotnet ef database update --project
   src/backend/Source` is optional there. Commit the migration.
4. **Redis.** Outside the Testing environment the API needs Redis (`ConnectionStrings:Redis`,
   default `localhost:6379`) and prefixes every key with `Redis:InstanceName`, which the generator set
   to `<name>:` (`<name>_test:` in Testing) so several apps can share one Redis server. The project's
   `docker-compose.yml` runs PostgreSQL (user and password `postgres`, unless `DEV_POSTGRES_PASSWORD`
   says otherwise — match it in the connection strings) and Redis with the password `redis` (or
   `DEV_REDIS_PASSWORD`, matched in `ConnectionStrings:Redis` as `localhost:6379,password=<password>`) for development:

   ```sh
   docker compose up -d
   ```

   The ports are bound to loopback and the passwords are development defaults; a shared or deployed
   Redis needs a strong password or ACL (and TLS) in `ConnectionStrings:Redis`, supplied through
   secure configuration. The backend tests (`dotnet test`) do not need Redis.
5. **Run the API.**

   ```sh
   dotnet run --project src/backend/Source
   ```

   It listens on `http://localhost:5000` (routes under `/api`). Swagger is served in Development,
   health at `/health`, and the Hangfire dashboard at `/hangfire` (a caller holding `Hangfire.Dashboard`;
   multi-tenant: a platform-scoped permission, held by the seeded `admin`). Every start — in every
   environment — reconciles the permission catalogue and seeds, when absent:

   **Multi-tenant:**
   - the **Default** tenant (identifier `default`);
   - `admin` — the platform account: no tenant membership, signs in to platform scope
     (tenants, editions, platform roles, Hangfire);
   - `tenantadmin` — administrator of the Default tenant, with sample notifications.

   Locally both use the password `Admin#123` (`Seed:PlatformAdminPassword`, `Seed:TenantAdminPassword`).
   Sign in as `admin` at `http://app.localhost:3000` and as `tenantadmin` at
   `http://default.localhost:3000`.

   **User-facing:**
   - `admin` — the administrator, in the `Admin` role, which holds every permission;
   - the `User` role that sign-up assigns, with no administration permissions;
   - culture-neutral SEO rows for `/`, `/about` and `/contact`.

   Locally `admin` uses the password `Admin#123` (`Seed:AdminPassword`). Sign in at
   `http://localhost:3000/admin`.

   The password sits in the `Seed` section of `appsettings.json` and the Development/Testing files, the
   same in every project and applied only when an account is created; the project's `AGENTS.md` names
   the accounts for browser testing. Production seeds them with the random `SEED_ADMIN_PASSWORD` from
   the root `.env`, and the API refuses `Admin#123` outside Development/Testing.
6. **Run the web app.**

   ```sh
   cd src/frontend/web
   pnpm install
   pnpm dev
   ```

   It serves `http://localhost:3000` (the origin `Web:Domains` allows for CORS). `.env.development`
   points `API_INTERNAL_URL` (the Next.js server's own fetches) at `http://localhost:5000/api`; the
   browser calls the API as the relative `/api`, which the dev proxy `pnpm dev` starts routes to it.
   From the project root, `pnpm dev` starts all of it at once — PostgreSQL and Redis, the API, and
   the web app on :3001 behind the dev proxy on :3000 — or the ports `DEV_WEB_PORT`, `DEV_PROXY_PORT`
   and `DEV_API_PORT` in the root `.env` name, which the generator moves past any port already taken.

   - **Multi-tenant:** the host is the tenant, so the sign-in page has no tenant field: sign in as
     `tenantadmin` at `http://default.localhost:3000` (the Default tenant), and as `admin` at
     `http://app.localhost:3000` (the platform). Sign up for a new tenant on `http://app.localhost:3000`
     once **Settings → General → Allow sign-up** is on.
   - **User-facing:** the public site is `http://localhost:3000` — every page but `/admin` and
     `/account` is open without a session. Sign in as `admin` at `http://localhost:3000/admin`;
     visitors sign up at `/signup`. Sign-up and the role it assigns are under
     **Admin → Settings → General**, and each public page's SEO under **Admin → SEO**.
7. **Tests and the gate.** `dotnet test --project src/backend/Tests` needs PostgreSQL reachable with the
   `appsettings.Testing.json` connection string and the `Initial` migration in place; the run
   migrates and seeds `<name>_test` and deletes it at the end; it needs no Redis. From the root, `pnpm gate`
   (`-- --fast` skips the production web build) runs the build, backend tests, web
   lint/typecheck/vitest, the engine and hook tests and `next build`; it runs `pnpm install --frozen-lockfile` in the web app
   when `node_modules` is missing.
8. **Before deploying anywhere non-development**, supply `Auth:Jwt:Key` (>= 32 chars),
   `Auth:Jwt:Issuer` and `Auth:Jwt:Audience` through secure configuration — startup refuses to boot
   with the placeholder key outside Development/Testing. `Web:Domains` must list the real front-end
   origins, `Database:ApplyMigrationsOnStartup` defaults to false there (run
   `dotnet ef database update` explicitly), and the seeded accounts' passwords should be changed in the
   app. For the Docker stack, the generated root `.env` already holds every secret
   `docker-compose.prod.yml` needs (`SEED_ADMIN_PASSWORD` for the administrators), and the SMTP values
   are left to fill in. Then:

   - **Multi-tenant:** point DNS A records for `app.<DOMAIN>` and `*.<DOMAIN>` at the server, set
     `DOMAIN`, `PUBLIC_URL` (`https://app.<DOMAIN>`) and `TENANT_URL_TEMPLATE`
     (`https://{tenant}.<DOMAIN>`).
   - **User-facing:** point a DNS A record for `<DOMAIN>` (and `www.<DOMAIN>`, which redirects to it)
     at the server, set `DOMAIN` and `PUBLIC_URL` (`https://<DOMAIN>`), and once it runs set the site's
     public URL under **Admin → Settings → SEO** so canonical and sitemap addresses use it.

   Start it with `docker compose -f docker-compose.prod.yml --env-file .env up -d --build`. To put it on
   a VPS behind Coolify instead, push the project and run
   `pnpm deploy:vps --host <ip> --domain <domain> --email <email>` — a user-facing project is
   served at `<domain>` itself, with `--www` adding `www.<domain>` as a redirect (see the README's
   **Deploy to a VPS** section).

## Then

The generated project's `AGENTS.md`, `.claude/skills` and `specs/README.md` carry the code guides and
the spec-driven workflow: `/spec <what you want built>` writes a spec, `/spec-plan specs/<name>.md`
splits it into tasks, and `/spec-build specs/<name>.md` builds them. Review `agentic.config.json` — `project.workflow` (`solo`, or `team`
when several developers share the repository), `project.branch` / `project.baseBranch`,
conventions, departments — since it is the one project-specific file of the tooling. This scaffolding
guide and `template-maintenance` are not in the generated project.
