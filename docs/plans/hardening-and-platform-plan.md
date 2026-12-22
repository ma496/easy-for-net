# Hardening and platform plan

Written 2026-12-22 from a read-only audit of `src/multi-tenant` (with a parity check of
`src/user-facing`) covering security, rate limiting, notifications, user actions (audit),
the web app, infrastructure and CI. Unless noted, every item applies to **both templates**:
they share no code, so each fix is made twice.

Each phase below is meant to become one spec (`/spec` → `/spec-plan` → `/spec-build`). They are
ordered by risk; phases 1–3 should land before the next tool release.

Severity: **H** high · **M** medium · **L** low. Paths are relative to
`src/multi-tenant/backend/Source` (API) or `src/multi-tenant/frontend/web` (web).

---

## Phase 1 — Close the exploitable holes (spec: `security-hardening`)

| # | Sev | Finding | Fix |
|---|---|---|---|
| 1.1 | **H** | **Stored XSS through file upload.** `FileUploadEndpoint` stores the client's `Content-Type` and extension; `FileGetEndpoint.cs:48` streams it back inline with that type, on the app origin, with no `nosniff`/CSP. A permission-less member uploads `x.html`/`.svg`, sends the link to an admin, and the script calls admin APIs as them. | Allow-list extensions + types; derive the type server-side (magic bytes); serve `Content-Disposition: attachment` except for a safe raster-image list; add `X-Content-Type-Options: nosniff` and `Content-Security-Policy: sandbox` on file responses. Decide whether upload needs a `File_Upload` permission. |
| 1.2 | M | **HTML injection in error alerts.** `lib/utils/api-error-alert.ts:10-14` builds `<li>${m}</li>` from API messages and passes it as SweetAlert `html`; titles are also rendered as HTML. Tenant admins can override translations (`TextUpdateEndpoint`), so they can plant script for every user of the tenant. | Escape messages or build DOM nodes; use `titleText`/`text`, never `html`/`title` for translated or server strings. Add a vitest that pins it. |
| 1.3 | M | **Profile edit can delete someone else's file.** `UpdateProfileEndpoint.cs:42,54` checks `Image` only for shape, then deletes the old image — bypassing `File_Delete`. (User-facing: any user can delete any app file.) | Accept only a file owned by the caller's account; check ownership before set and before delete. |
| 1.4 | M | **Email change without re-authentication.** `UpdateProfileEndpoint.cs:39` → stolen session or 1.1 → change email → `forget-password` → permanent takeover. | Require current password; move the address only after a confirmation link to the new address; notify the old address; revoke other sessions. |
| 1.5 | M | **Raw reset/verify tokens in Hangfire job arguments.** `EmailBackgroundJobs.cs:66` serialises the full email body (with token) into `hangfire.job`; visible on the dashboard and to any DB reader/backup. | Enqueue user id + purpose only; create the token and body inside the job (or protect it with Data Protection). |
| 1.6 | L | Tenant admin can add another tenant's user by GUID without consent (`TenantMemberAddEndpoint.cs:92`): leaks PII cross-tenant and blocks tenant B's admins (`UserSharedAcrossTenants`). | Invitation flow the user accepts (pairs with Phase 4 notifications/email). |
| 1.7 | L | SMTP host not validated against internal addresses (`External/Email/EmailSettings.cs:32`); latent SSRF once a tenant-scoped mail is sent. `GET /settings` also shows the platform's SMTP host/user to tenant admins. | Internal-address validator (resolve, reject loopback/private/link-local/compose names) and re-check at connect; or mark SMTP settings platform-only. |
| 1.8 | L | Refresh tokens have no reuse detection (`AuthTokenService.cs`). | Token families: a replayed used token revokes the session. |

## Phase 2 — Rate limiting and brute-force protection (spec: `rate-limits`)

| # | Sev | Finding | Fix |
|---|---|---|---|
| 2.1 | **H** | **On Coolify every anonymous request shares one bucket.** Traefik → Caddy (`trusted_proxies private_ranges`) → API with `TrustAllProxies` and default `ForwardLimit = 1` → the API keys on Traefik's IP. 300/min shared by every login/signup/refresh on the platform. Server-side fetches from Next (`lib/server/api-fetch.ts`) are likewise keyed on the web container IP. | Replace `TrustAllProxies` with `KnownIPNetworks` = the Docker private ranges and `ForwardLimit = null` (or 2 for Coolify); have the web server forward the visitor's `X-Forwarded-For`; prefix partition keys `u:` / `ip:`. Add a test for the key. |
| 2.2 | M | **No per-endpoint policies.** Nothing uses `RequireRateLimiting`/`Throttle`. | Named policies: `auth-strict` (≈10/min/IP + ≈5/min per normalized username/email) for `account/token`, `refresh-token`, `sign-in-ticket/redeem`, `reset-password`, `verify-email`; `email-send` (≈3/15 min per address and IP) for `forget-password`, `resend-verify-email`, `signup`; `upload` token bucket per user; `export` (≈5/min/user) for `All=true` lists; a generous `public` policy for localization and `tenants/host`/`tls-allowed`. All configurable from `RateLimit:*`. |
| 2.3 | M | **No account lockout; user enumeration by timing.** No failure counter anywhere; unknown user returns before PBKDF2 (`TokenEndpoint.cs:59`) — also a CPU-DoS lever (600k iterations). | `AccessFailedCount` + `LockoutEnd` on `User` (or Redis counter) with exponential back-off and `ErrorCodes.AccountLockedOut`; hash a dummy password for unknown users; reset on success. |
| 2.4 | M | **429 is an empty body with no `Retry-After`**; the web shows "Error" + the 500 text; **a 429 on refresh signs the user out** (`store/api/_app-api.ts:64-111`). | `OnRejected` writes ProblemDetails with `tooManyRequests` code + `Retry-After`; add `error.429` keys in every locale; base query backs off instead of `leaveSignedOut()` on 429. |
| 2.5 | M | Limiter is per-process memory: N replicas allow N×limit. | Redis-backed limiter (Redis is already required) — fixed/sliding window via Lua or `RedisRateLimiting.AspNetCore`. |
| 2.6 | L | Per-tenant / per-plan limits are impossible today (tenant unknown at `UseRateLimiter`). | Optional: a plan feature `RateLimit.RequestsPerMinute` enforced in a FastEndpoints pre-processor after `TenantContextProcessor`, with a cached value. Also caps on total uploads/storage per tenant. |

## Phase 3 — Security headers, deployment and backups (spec: `deploy-hardening`)

| # | Sev | Finding | Fix |
|---|---|---|---|
| 3.1 | **H** | **No backups** of `postgres-data`, `api-uploads`, `api-keys` (losing keys kills every session). | Scheduled `pg_dump` sidecar (or Coolify scheduled backups) + off-site copy of uploads and keys; documented restore drill. |
| 3.2 | **H** | **Coolify dashboard on plain HTTP** (ports 8000/6001/6002 opened by `scripts/deploy/vps/remote.sh:252,255,371`); root password printed and stored in plaintext. | Keep 8000 closed (SSH tunnel) or front it with HTTPS on a subdomain; never print the password. |
| 3.3 | M | **No security headers** for HTML (no CSP, `frame-ancestors`/XFO, `Referrer-Policy`, `nosniff`, `Permissions-Policy`; HSTS only on API responses; `X-Powered-By` sent). Reset links carry `?token=` → Referer leak. | Set them in both Caddyfiles (one place for API + web) and `poweredByHeader: false`; CSP with a nonce for `theme-script.tsx`. Start CSP in report-only. |
| 3.4 | M | Hangfire dashboard public and open to **any** platform account, including trigger/delete. | Require a dedicated platform permission (`Platform_Jobs`), or don't route `/hangfire` publicly. |
| 3.5 | M | Coolify `install.sh` run as root unpinned (`remote.sh:280-283`). | Pin a version, verify checksum. |
| 3.6 | M | No healthchecks for `api`/`web`/`proxy`; `/health` checks nothing. | `AddNpgSql` + `AddRedis` checks, `/health/ready` vs `/health/live`; compose healthchecks + `depends_on: service_healthy`. |
| 3.7 | M | No resource limits or log rotation in compose; floating image tags. | `mem_limit`/`cpus`, `logging: max-size/max-file`; pin images by digest (Renovate keeps them fresh). |
| 3.8 | L | Migrations on startup (unsafe with >1 replica); JWT issuer/audience left at placeholders. | Separate migrate step when scaling; startup guard for placeholder issuer/audience. |
| 3.9 | L | CSRF relies on SameSite; all tenant subdomains are same-site. | Reject state-changing requests whose `Origin` doesn't match the host. |

## Phase 4 — Notifications (spec: `notifications-v2`)

The real-time core (hub, publish-after-commit, read cursor, retention job, reconnect back-off) is
sound. Gaps:

**Bugs / performance**

| # | Finding | Fix |
|---|---|---|
| 4.1 | `NotificationVisit` has no index leading with `UserId` (`NotificationVisitConfiguration.cs`); mark-all-as-read delete and retention cleanup scan the table. | Unique `(UserId, NotificationId)` + a `NotificationId` index for the FK. |
| 4.2 | No index on `Notification.CreatedAt`; retention batches scan. | BRIN (or b-tree) on `CreatedAt`. |
| 4.3 | Mark-all-as-read cursor uses the app clock; a broadcast committed just after can be hidden. | Cursor from DB `now()` (or a safety margin). |
| 4.4 | Post-commit fan-out publishes sequentially (`NotificationCommitInterceptor.cs:61-67`); 5,000 recipients = 5,000 serial Redis publishes in the request. | Bounded parallel / `Clients.Users(...)` batches, or hand large fan-outs to a job. |
| 4.5 | `TenantMemberAddEndpoint` commits the membership before raising its notification — not atomic. | One transaction. |
| 4.6 | Search runs `ILIKE` on translation **keys**, not text users see. | Drop it or search translated text. |
| 4.7 | Web calls a non-existent `POST /notifications` (`notifications-api.ts:41-48`); endpoints return hard-coded English messages. | Remove; return no message or a coded one. |
| 4.8 | Each push invalidates the list tag → every open list refetches after a broadcast. | Insert the pushed row into the RTK cache instead. |

**Events that should notify (only `TenantMemberAdd` raises one today)**

| Event | Audience | Channel |
|---|---|---|
| Password changed / reset, email changed, new sign-in (new device/IP), account locked | the user | in-app + **email** |
| Added to / removed from tenant, roles changed | the user | in-app + email (added) |
| Tenant suspended / reactivated, plan (edition) changed | tenant-wide | in-app |
| Seat limit reached (`TenantMembershipService`) | tenant admins | in-app |
| Account deactivated | the user | email |

Remove the sample keys nothing raises (`orderCompleted`, `paymentFailed`, …) or keep them seed-only
and say so.

**Features**
- `NotificationPreference` (user × group × channel in-app/email), checked in `NotificationService`;
  security notices not opt-out-able.
- Localized email channel (subjects are hard-coded English today, e.g. "Reset Password").
- Optional `ActionUrl` so a notification opens the thing it is about; mark read on open.
- Toast on arrival (the pushed payload is ignored in `hooks/use-notification-hub.ts`).
- Bulk delete / "delete all read" / dismiss an audience row for oneself.
- Optional: one socket per browser via a BroadcastChannel leader tab.

## Phase 5 — Audit and activity log ("actions") (spec: `audit-log`)

Nothing records who did what. `AuditableEntity` keeps only the latest `CreatedBy/UpdatedBy`, soft
delete has no `DeletedBy`, and `ExecuteUpdate`/`ExecuteDelete` skip stamping.

- `AuditLog` entity (`TenantId?`, `UserId`, `Action`, `EntityType`, `EntityId`, `Changes` JSON with
  secrets redacted via `[SecretSetting]`, IP, user agent, `CreatedAt`), tenant-filtered.
- Written by a `SaveChangesInterceptor` for entity changes plus explicit calls for HTTP-level actions.
- **Security events**: sign-in success/failure, lockout, password/email change, session revocation,
  tenant switch, role/permission grants, settings changes, plan changes.
- `DeletedBy` on soft delete.
- Permissions `AuditLog_View` (tenant scope) and platform equivalent; a list screen with filters
  (actor, action, entity, date) and export; its own retention job and setting.
- Tests: isolation (tenant A never sees B's audit rows), redaction of secrets.

## Phase 6 — Bulk actions and UX robustness (spec: `bulk-actions-and-ux`)

- **Bulk actions**: every table sets `enableRowSelection={false}`; `checkbox-cell.tsx` is unused; no
  endpoint takes a list of ids. Add selection + a bulk toolbar (delete, activate/deactivate users,
  mark notifications read/delete) with `ids[]` endpoints that check permission and tenant per row
  and revoke sessions where required.
- `app/[lang]/error.tsx`, `app/global-error.tsx`, per-group error boundaries and `loading.tsx`.
- A11y: keyboard-reachable clear buttons (`form-select.tsx`, `select.tsx`, `form-multi-select.tsx`,
  `form-lazy-select.tsx`), `treeview.tsx` clickable span → button, skip-to-content link.
- Remove unused dependencies (`easymde`, `react-simplemde-editor`, `highlight.js`, `@fullcalendar/*`,
  `react-countup`, `react-images-uploading`, `yet-another-react-lightbox`,
  `@x1mrdonut1x/nouislider-react`, `react-click-away-listener`, `react-hook-form`,
  `@hookform/resolvers`, `@emotion/react`, `@tanstack/match-sorter-utils`, `jwt-decode`,
  `sweetalert2-react-content`, `@types/react-redux`); move `typescript` to devDependencies.
  Verify each with a grep before removing.
- Optional TOTP two-factor sign-in (builds on 2.3 and 5).

## Phase 7 — CI, dependencies and observability (spec: `ci-and-observability`)

- **No CI exists.** GitHub Actions workflow: `pnpm gate` with a PostgreSQL service container (both
  templates + tool tests), on PRs and `main`. Shipped to generated projects too (add `.github` to the
  generator's root-file list).
- Dependabot or Renovate for npm, NuGet, Docker and Actions; `pnpm audit` and
  `dotnet list package --vulnerable` in CI (the manual `Microsoft.Bcl.Cryptography` pin then has a
  watcher).
- Confirm dynamic sort fields (`System.Linq.Dynamic.Core`) are whitelisted in every list validator.
- OpenTelemetry (ASP.NET Core, EF Core, Npgsql, Redis, Hangfire) with an OTLP exporter toggled by
  config; JSON console logs in production; Next.js `instrumentation.ts`; metrics for rate-limit
  rejections, lockouts and hub connections.

---

## Suggested order and sizing

| Order | Phase | Size | Why first |
|---|---|---|---|
| 1 | 1 Security hardening | M | Exploitable today (1.1 is admin takeover) |
| 2 | 2 Rate limits | M | 2.1 lets one abuser lock everyone out of sign-in on Coolify |
| 3 | 3 Deploy hardening | M | Data loss (no backups) and an exposed admin panel |
| 4 | 7 CI (workflow + Dependabot only) | S | Protects everything after it |
| 5 | 5 Audit log | L | Foundation for security notifications and incident response |
| 6 | 4 Notifications v2 | L | Uses audit/security events as triggers |
| 7 | 6 Bulk actions + UX | M | Product polish |
| 8 | 7 Observability | M | Once the surface is stable |

## Open questions

1. Should file upload require its own permission, or stay open to every member of a tenant with
   the plan feature?
2. Adding members: switch to an invitation the user accepts (1.6), or keep direct add and restrict
   it to users with no other membership?
3. Lockout store: columns on `User` (durable, audited) or Redis counters (cheap, lost on flush)?
4. Should the GitHub Actions workflow ship to generated projects, or stay in this repository only?
5. Is two-factor sign-in (TOTP) in scope for this round?
