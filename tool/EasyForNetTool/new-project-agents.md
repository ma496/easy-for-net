# AGENTS.md

A multi-tenant SaaS: an ASP.NET 11 API (`src/backend/{Source,Tests}`: FastEndpoints, EF Core, PostgreSQL, Redis,
Hangfire) and a Next.js 16 web app (`src/frontend/web`: React 19, RTK Query, Tailwind). The host chooses the
tenant: the platform is at `app.<domain>`, each tenant at `<tenant>.<domain>`.

## Commands

Run from the repository root. PostgreSQL and Redis come from `docker compose up -d`.
In a git worktree, run `pnpm worktree:setup` first: it gives the worktree its own databases, ports and packages.

```sh
pnpm dev                    # the whole app: PostgreSQL, Redis, the API, the web app
pnpm gate --changed         # build, tests, lint and types for what changed
pnpm verify --autostart     # the same, plus a live API check: run it before calling work done
dotnet build EasyForNet.slnx
dotnet test --project src/backend/Tests --filter-class "*UserCreateTests"
dotnet ef migrations add <Name> --project src/backend/Source
```

In `src/frontend/web`: `pnpm lint`, `pnpm exec tsc --noEmit`, `pnpm exec vitest run <file>`.

## Rules

- Never read or write `.env*` or `appsettings.<Environment>.json`: they hold live secrets. Ask the user.
- Never deploy, merge a pull request or push to `main`: those are the user's.
- The schema changes through EF migrations only.
- Code follows `CODING_STANDARDS.md`.

## Read before changing an area

- `docs/architecture/backend.md`: slices, permissions, settings, localization, sessions, errors, tests.
- `docs/architecture/frontend.md`: routing, translations, RTK Query, the same-origin API.
- `docs/development.md`: every command, CI, Dependabot, MCP servers, the GitHub account.
- `src/frontend/web/AGENTS.md`: this Next.js version differs from what you know.
- `scripts/AGENTS.md`: the tooling.

## Local sign-in

The password is `Admin#123` for both, in Development and Testing only.

| Account | What it is | Sign in at |
|---|---|---|
| `admin` | the platform account | `http://app.localhost:3000` |
| `tenantadmin` | the Default tenant's administrator | `http://default.localhost:3000` |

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
