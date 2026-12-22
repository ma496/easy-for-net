Back up every deployment, close the Coolify dashboard, send security headers and harden the shipped compose files
Status: building

A deployed project today backs up nothing: losing the `postgres-data`, `api-uploads` or `api-keys`
volume loses the data, the files or every encrypted setting and session. The VPS deploy script opens
Coolify's dashboard to the internet over plain HTTP and prints its root password. HTML pages carry no
security headers. In the multi-tenant template, any platform account can open the Hangfire dashboard
and trigger or delete jobs. `/health` checks nothing, so compose cannot wait for a healthy API. This is
Phase 3 of `docs/plans/hardening-and-platform-plan.md`, in both templates and their deploy files.

## Scope

**Backups (both templates)**
- A `backup` service in `docker-compose.prod.yml` and `docker-compose.coolify.yml`, and the
  user-facing overlay's copies.
  - It runs nightly at a time `.env` can change.
  - It writes a `pg_dump` (custom format) of the database, plus a tar of `api-uploads` and `api-keys`,
    into a `backups` volume.
  - It keeps a number of days `.env` can change (default 14).
  - Its image is pinned, and it holds no secret but what it is given.
- **Off-site copy:** when `BACKUP_S3_ENDPOINT`, `BACKUP_S3_BUCKET`, `BACKUP_S3_ACCESS_KEY` and
  `BACKUP_S3_SECRET_KEY` are set in `.env`, each backup is also uploaded to that S3-compatible bucket.
  When they are empty, it stays local and the log says so once a night.
- `.env.docker.example` documents every new variable.
- `scripts/deploy/vps/remote.sh` leaves the S3 values empty unless they are passed in, and says where
  backups go.
- **Restore drill:** a written, step-by-step procedure in the generated project's README
  (`tool/EasyForNetTool/new-project-readme.md` and `user-facing-readme.md`).
  - It restores the database dump, the uploads and the keys into a fresh stack.
  - It shows how to check a backup is usable.
- **A restore script** inside the backup image, used by the drill. It refuses to restore over a
  database that already has tables unless it is given an explicit `--replace` flag.

**Coolify dashboard and installer (`scripts/deploy/vps/remote.sh`, `scripts/deploy-vps.mjs`)**
- The script no longer opens 8000, 6001 or 6002 in ufw or firewalld.
  - A re-run on a server where it opened them earlier removes those rules.
- The final message prints an `ssh -L 8000:localhost:8000 <user>@<host>` line (with the SSH port when
  it isn't 22) and the local URL to open.
- The Coolify root password is never printed. It is written only to the existing state file, owned by
  root and mode 600, and the message names that file.
  - The app's seeded admin password follows the same rule.
- Coolify's installer is downloaded from a pinned version, checked against a checksum kept in the
  script, and refused when it doesn't match.
  - The version and checksum are one place to bump.
- The script's tests (`scripts/tests/`, following the lesson on testing the VPS deploy script through
  its pure helpers) cover the firewall rules, the printed message and the checksum refusal.

**Security headers (both templates)**
- **Set in Caddy, for every response:** both `docker/Caddyfile` and `docker/Caddyfile.coolify`, and
  the overlay's copies.
  - `X-Content-Type-Options: nosniff`
  - `Referrer-Policy: strict-origin-when-cross-origin`. Reset and confirm links carry `?token=`.
  - `X-Frame-Options: DENY` and `Permissions-Policy` (camera, microphone, geolocation and similar off)
  - `Strict-Transport-Security` (one year, includeSubDomains), in both files.
  - The `Server` and `X-Powered-By` headers are removed.
- `next.config.js` sets `poweredByHeader: false`.
- **Content-Security-Policy, report-only:** Next's proxy (`proxy.ts`) sets
  `Content-Security-Policy-Report-Only` on HTML responses with a per-request nonce.
  - `theme-script.tsx`, and any other inline script, carries the nonce.
  - The policy allows the app's own origin, the API and hub on the same origin, and the image and
    font sources the app uses.
  - Violations are reported to a small anonymous endpoint, rate-limited under `public`, that logs them
    at Warning without storing them.
  - Enforcing the policy is a later change, once reports are clean.
- Development keeps working: `next dev` needs `unsafe-eval` and its HMR socket, and the
  development policy allows them.

**Hangfire dashboard (multi-tenant)**
- A Platform-scoped permission `Allow.Hangfire_Dashboard` (`Hangfire.Dashboard`).
  - It is defined in the provider that owns platform operations, and mirrored in `allow.ts`.
  - The seeded platform administrator role holds it through the existing sync.
- `HangfireAuthorizationFilter` checks that permission on the session in place of `IsPlatform`, as
  the user-facing template's filter does.
- Any web link to `/hangfire` is shown only to holders.

**Health checks and compose (both templates)**
- **The API:**
  - `/health/live` answers without touching dependencies.
  - `/health/ready` checks PostgreSQL and Redis. Redis is skipped under Testing.
  - `/health` keeps its current meaning for the smoke check and the development response.
- **Compose healthchecks** for `api`, `web` and `proxy`, using a probe that exists in each image.
  `depends_on: condition: service_healthy` orders the start: postgres and redis, then api, then web,
  then proxy.
- **Images:** postgres, redis, caddy and the backup image are pinned by digest, with the tag kept
  beside it as a comment.
- **Limits:** every service gets a memory limit and a CPU limit sized for the 2 GB minimum the
  deploy script checks.
- **Logs:** every service gets `logging` with `max-size` and `max-file`.

**JWT placeholders (both templates)**
- Outside Development and Testing, the API refuses to start while `Auth:Jwt:Issuer` or
  `Auth:Jwt:Audience` is still the `appsettings.json` placeholder, as it already does for the key.
- The compose files pass `Auth__Jwt__Issuer` and `Auth__Jwt__Audience` from `.env`, defaulting to the
  public URL.
- `.env.docker.example` and the generator's `.env` writer fill them in.

**Origin check on state-changing requests (both templates)**
- A middleware early in the pipeline refuses a cookie-authenticated POST, PUT, PATCH or DELETE whose
  `Origin` (or, when that is absent, `Referer`) does not match the request's host after the forwarded
  headers. It answers 403 with the new code `crossOriginRequest`.
- Requests carrying a bearer token and no auth cookie are not checked.
- Anonymous endpoints that take a cookie are checked like any other.
- The notification hub keeps its own origin check.

**Docs**
- `docs/architecture/backend.md`, `docs/architecture/frontend.md` and the embedded `AGENTS.md` and
  README files describe the backups, the headers and CSP, the health endpoints, the dashboard
  permission, the Origin check and the JWT guard.
- The VPS deploy section says how to reach the Coolify dashboard.

## Out of scope — do not touch

- Enforcing the CSP. This spec ships it report-only.
- A separate migration step for running several API replicas.
- CI, Dependabot or Renovate (Phase 7). Pinned digests are bumped by hand until then.
- Audit logging and notifications (Phases 4 and 5).
- Coolify's own backup feature, and any change to Coolify beyond the installer pin and the firewall.
- The rate-limit policies and the session store.

## Done when

- `pnpm verify` passes, and the full backend suites pass in both templates.
- **Backend tests** (both templates):
  - `/health/live` answers 200, and `/health/ready` reports PostgreSQL.
  - A cookie-authenticated POST with a foreign `Origin` answers 403 `crossOriginRequest`, while the
    same request with the host's own origin, or with a bearer token, succeeds.
  - The API refuses to start under Production with the placeholder issuer or audience.
  - Multi-tenant: a platform account without `Hangfire.Dashboard` is refused the dashboard and one
    holding it is let in.
  - The CSP report endpoint accepts a report and refuses an oversized body.
- **Web tests** (Vitest, both templates): the proxy sets a report-only CSP with a nonce that the theme
  script carries, and sets none on non-HTML responses.
- **Script tests:** the VPS deploy helpers open no dashboard ports, print no password, print the SSH
  tunnel line, and refuse an installer whose checksum doesn't match.
- **Checked by hand:**
  - `docker compose -f docker-compose.prod.yml up` on a local machine brings every service up
    healthy in order.
  - The `backup` service, run once on demand, writes a dump and two tars.
  - The restore drill, followed on a fresh stack, brings the data, the uploaded files and a
    previously saved secret setting back.
  - Every HTML page has the headers, with no CSP report raised while the app is used normally,
    signed in and out, on both templates.

## Decisions

- **Backup image:** built from `docker/backup.Dockerfile`, a pinned postgres-alpine base with tar,
  rclone and a cron loop, so no third-party image ever holds the database password.
- **Closing the Coolify ports:** Docker-published ports bypass ufw and firewalld, so the deploy script
  drops outside traffic to 8000, 6001 and 6002 with rules in Docker's `DOCKER-USER` chain, kept
  across reboots by a small systemd unit. Loopback (the SSH tunnel) and Docker's bridges are let
  through.
- **HSTS:** set in Caddy in both setups, at one year with includeSubDomains. Coolify's Traefik may
  send the same header; a duplicate with the same value is harmless.
