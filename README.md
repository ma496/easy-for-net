# EasyForNet

### Build your app with AI agents on a solid, maintainable architecture.

Full-stack **ASP.NET 11 + Next.js 16** templates — a **multi-tenant SaaS** or a **user-facing web app** —
and a one-command CLI that gives your coding agents the structure, rules and guardrails to build
production-grade software — not just code that runs.

**[Web](https://easyfornet.com)** · **[Documentation](https://easyfornet.com/docs)** · **[Quick Start](https://easyfornet.com/docs/getting-started/quick-start)** · **[NuGet](https://www.nuget.org/packages/EasyForNetTool)** · **[GitHub](https://github.com/ma496/EasyForNet)**

---

## The Problem

Coding agents can ship an app in an afternoon — and leave you a mess you'll be untangling for months:

- **No architecture** – every feature shaped differently, logic leaking across modules.
- **Not optimized** – queries that load whole tables, N+1 calls, nothing that scales past one server.
- **Not secure** – auth bolted on, tenants that can read each other's data, secrets in the wrong place.
- **Not consistent** – each prompt invents its own conventions, and the codebase drifts with every change.

## The Solution

EasyForNet starts your project on a foundation built for agents to extend — and **checks** their work
instead of trusting it.

- 🏗️ **Architected** – vertical feature slices, one file per endpoint, and slice isolation enforced by architecture tests.
- ⚡ **Optimized** – lean projected queries, compile-time mapping, Redis sessions, background jobs and a scale-out-ready real-time hub.
- 🔒 **Secured** – server-side sessions revoked the moment access changes, tenant isolation from the session (multi-tenant), hierarchical permissions, guard hooks that block destructive commands.
- 🎯 **Consistent** – an `AGENTS.md`, 20+ skills and 7 specialist agents, written for the template you chose, teach every session the same conventions; reviewers sign off before anything is committed.
- 🧠 **Learns as it builds** – when a change hits a trap the guides do not mention, the lesson goes in `.claude/memory/lessons/`, and later work in the same area reads it first, so the project gets smarter with every task instead of rediscovering the same pitfalls.

## Quick Start

You need the **.NET 11 SDK**, **Node.js 24+** with **pnpm 10** (`npm install -g pnpm`, or `corepack enable`), **Git** and **Docker**, plus **[uv](https://docs.astral.sh/uv/)**
for the Claude Code MCP servers.

```sh
# 1. Install the CLI
dotnet tool install --global EasyForNetTool

# 2. Generate a project: the multi-tenant SaaS (the default) ...
dotnet efn cp -n my-shop
#    ... or the user-facing web app
dotnet efn cp -n my-shop -t user-facing
cd my-shop

# 3. Restore, build and add the initial migration
dotnet tool restore
dotnet build MyShop.slnx
dotnet ef migrations add Initial --project src/backend/Source

# 4. Run everything: PostgreSQL, Redis, the API and the web app
pnpm dev
```

- **Multi-tenant:** open **http://app.localhost:3000** and sign in as `admin` (the platform), or
  **http://default.localhost:3000** as `tenantadmin` (the Default tenant).
- **User-facing:** open **http://localhost:3000** for the public site, and **http://localhost:3000/admin**
  to sign in as `admin`.

Every seeded account uses the password `Admin#123` locally; production seeds them with a random one.

👉 Options, troubleshooting and next steps: [easyfornet.com/docs/getting-started/quick-start](https://easyfornet.com/docs/getting-started/quick-start)

## Build With AI Agents

Describe a feature, and a team of agents builds it the way the codebase expects:

```text
/feature add invoices with line items and PDF export
```

The lead agent loads the matching skills, delegates design, data, backend and frontend work to
specialists, runs the quality gate, has QA, security and code reviewers sign off, and commits — then
stops for your review.

For bigger work, describe it as a spec and build it task by task, in the same session:

```text
/spec add invoices with line items and PDF export   # asks what matters, writes specs/<name>.md
/spec-plan specs/invoices.md                        # splits it into ordered task files in .tasks/doing/
/spec-build specs/invoices.md                       # builds every task: design, build, verify, review, commit
```

Every task is verified, reviewed and committed on its own, and nothing is pushed or merged without
your say-so.

Agents can also look at the running app through the project's MCP servers (`.mcp.json`):

- **PostgreSQL:** read-only queries against the development database.
- **Redis:** read-only, since every write tool is denied.
- **Playwright:** drives a real browser.

Connections come from the project's own development settings, so nothing secret is committed.

The same agents, commands, skills and guards also work in **Codex CLI** and **OpenCode**, from copies
`pnpm agents:sync` writes from `.claude/` and commits beside it. A project is generated for Claude
Code alone unless `--harness` (`-H`) asks for more — `-H codex`, `-H opencode` or `-H all` — and
`pnpm agents:enable codex` (or `opencode`) adds one later. Install Codex CLI 0.179 or later
(`npm install -g @openai/codex`) or OpenCode 2.x (`npm install -g opencode-ai`), then start either from the project root
(`pnpm agent codex` or `pnpm agent opencode` to act as the clone's GitHub account), and in Codex trust
the project and turn on its hooks in `/hooks`. The generated project's README says what is
Claude-only.

## Two Templates

| | **Multi-tenant** (`-t multi-tenant`, the default) | **User-facing** (`-t user-facing`) |
|---|---|---|
| **For** | A SaaS sold to organizations | A public site or product with its own visitors |
| **Shape** | A subdomain per tenant, a platform admin area at `app.<domain>` | One domain: a public site at `/`, an admin area at `/admin`, visitor accounts at `/account` |
| **Only here** | Tenants, memberships and seats; editions (plans) with feature toggles and limits | Server-rendered public pages with SEO edited in the app: titles, Open Graph, JSON-LD, sitemap and robots |
| **Sign-up** | Creates a new tenant (off until the platform enables it) | Visitors join a configurable role (on by default) |

## What's Inside

| | |
|---|---|
| **Identity** | Users, roles, hierarchical permissions, sign-up, email verification, password reset |
| **Multi-tenancy** | A subdomain per tenant, isolated data, memberships and seats, platform admin area (multi-tenant) |
| **Plans** | Editions with feature toggles and limits per tenant (multi-tenant) |
| **SEO** | Per-page metadata, social cards, structured data, sitemap and robots, edited from the admin area (user-facing) |
| **Settings** | Typed run-time settings, overridable per tenant in the multi-tenant template, with encrypted secrets |
| **Real-time** | Persistent notifications pushed over SignalR |
| **Files & Email** | Uploads behind a pluggable storage provider; SMTP email through background jobs |
| **Localization** | Eight languages, right-to-left support, translations editable in the app |
| **Testing** | xUnit v3, architecture tests, Vitest and one quality gate: `pnpm gate` |
| **Deployment** | Docker Compose with automatic HTTPS, or one command to a VPS: `pnpm deploy:vps` |

**Stack:** ASP.NET 11 · FastEndpoints · EF Core 11 · PostgreSQL · Redis · Hangfire · SignalR · Next.js 16 · React 19 · RTK Query · Tailwind CSS 4

## Learn More

Everything else — architecture, backend and frontend guides, configuration, deployment and the AI
workflow — is at **[easyfornet.com](https://easyfornet.com/docs)**.

## Custom Development

If you want custom development, you can send me an email at [support@easyfornet.com](mailto:support@easyfornet.com).

## Support the Project

If EasyForNet saves you time, ⭐ [star it on GitHub](https://github.com/ma496/EasyForNet) — it helps others find it and keeps the project growing.
