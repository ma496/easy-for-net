# AGENTS.md

EasyForNet: application templates, and the `dotnet efn` CLI that turns one into a new project.

- `src/multi-tenant` (the default) and `src/user-facing`: each an ASP.NET 11 API (`backend/{Source,Tests}`) and a
  Next.js 16 web app (`frontend/web`). They share no code, so a fix that applies to both is made in both.
- `tool/EasyForNetTool`: the CLI. **Read the `template-maintenance` skill before changing it, a root file,
  `scripts/` or `.agents/`**: most of what is here is copied into every generated project, so keep it generic.

A generated project has `src/backend` and `src/frontend/web` whichever template it came from. Skills and
shipped docs name those paths; here they are `src/<template>/backend` and `src/<template>/frontend/web`.

## Commands

Run from the repository root. PostgreSQL and Redis come from `docker compose up -d`.
In a git worktree, run `pnpm worktree:setup` first: it gives the worktree its own databases, ports and packages.

```sh
pnpm dev [--app user-facing]    # the whole app: PostgreSQL, Redis, the API, the web app
pnpm gate --changed             # build, tests, lint and types for what changed
pnpm verify --autostart         # the same, plus a live API check: run it before calling work done
dotnet test --project src/multi-tenant/backend/Tests/Backend.Tests.csproj --filter-class "*UserCreateTests"
dotnet test --project tool/EasyForNetTool.Tests/EasyForNetTool.Tests.csproj
dotnet ef migrations add <Name> --project src/multi-tenant/backend/Source/Backend.csproj
```

In a `frontend/web`: `pnpm lint`, `pnpm exec tsc --noEmit`, `pnpm exec vitest run <file>`.

## Rules

- Never read or write `.env*` or `appsettings.<Environment>.json`: they hold live secrets. Ask the user.
- Never deploy, merge a pull request or push to `main`: those are the user's.
- The schema changes through EF migrations only.
- Code follows `CODING_STANDARDS.md`.

## Read before changing an area

- `src/<template>/overlay/docs/architecture/{backend,frontend}.md`: how each template works.
- `src/<template>/overlay/docs/development.md`: every command, CI, Dependabot, MCP servers, the GitHub account.
- `docs/lessons/`: traps earlier work hit; the file names say what each one is about.
- `src/<template>/frontend/web/AGENTS.md`: this Next.js version differs from what you know.
- `scripts/AGENTS.md`: the tooling.

A file in `src/<template>/overlay/` replaces the shared one at the same path for that template: change both.

## Local sign-in

The password is `Admin#123` everywhere, in Development and Testing only. Multi-tenant: `admin` (the platform) at
`http://app.localhost:3000`, `tenantadmin` at `http://default.localhost:3000`. User-facing: `admin` at
`http://localhost:3000/admin`.

## Workflow

Skills live in `.agents/skills/`, for every agent. The user starts these by name (`/name` in Claude Code,
`$name` in Codex, `@name` in OpenCode):

1. `grill-with-docs`: settle the idea by interview, before any code.
2. `to-spec`, then `to-tickets`: only when the work needs more than one session.
3. `implement`: one ticket per fresh session. It works test-first, commits, then runs `code-review`.
4. `retro`: improve this setup after a session.

`ask-matt` says which skill fits. Before writing code, read the project skill for the area
(`backend-endpoint`, `frontend-crud`, `permissions`, …): each one is the shape existing code follows.

Done means `pnpm verify --autostart` passes, and a changed screen was looked at in the browser
(`pnpm stack up`, the `playwright` MCP server, `pnpm stack down`).

## Agent skills

### Issue tracker

Specs and tickets are markdown files in `.scratch/<feature>/`. See `docs/agents/issue-tracker.md`.

### Triage labels

The five default labels. See `docs/agents/triage-labels.md`.

### Domain docs

Single-context: `GLOSSARY.md` and `docs/adr/` at the root. See `docs/agents/domain.md`.
