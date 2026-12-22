Rate-limit sign-in, account email and heavy endpoints per visitor, and lock an account out for a while after repeated failed sign-ins
Status: building

Today the API has one global limiter, 300 requests a minute per signed-in user or IP address. Behind
Coolify's Traefik, every anonymous request reaches the API from the same proxy address, so all
visitors share one bucket and one abuser can lock everyone out of sign-in. Nothing limits sign-in,
password-reset or verification mail on its own. Nothing counts failed passwords. An unknown username
also answers before the slow password hash, which shows which accounts exist. When the limiter does
refuse, it sends an empty 429, and a 429 on the session refresh signs the user out. This spec fixes
those, in both templates, as Phase 2 of `docs/plans/hardening-and-platform-plan.md`.

## Scope

**The visitor's real address (both templates)**
- `Program.cs` stops trusting every proxy. `ForwardedHeaders:TrustAllProxies` is replaced by a
  setting that trusts only the private ranges: 10/8, 172.16/12, 192.168/16, loopback, and IPv6
  ULA and link-local. With it, `ForwardLimit` is null, so the API walks back through `X-Forwarded-For`
  past every trusted proxy (Traefik, then Caddy) to the first public address.
  - A client that writes its own `X-Forwarded-For` gets no further than its own public address.
  - Without the setting, only loopback is trusted, as today.
  - Every compose file that sets `TrustAllProxies` switches to the new setting: `docker-compose.prod.yml`
    and `docker-compose.coolify.yml`, and the user-facing overlay's copies.
  - The comments in `docker/Caddyfile` (and the overlay's copy) are updated.
- Server-side fetches from the web app (`lib/server/api-fetch.ts`, `serverApiRequestHeaders`) forward
  the visitor's `X-Forwarded-For`, so the API does not key them on the web container's address.
- Partition keys are prefixed `u:<userId>` and `ip:<address>`, so a user id can never collide with
  an address.

**Named policies (both templates, unless marked multi-tenant)**
- The global limiter stays as it is, 300 a minute per user or IP. These named policies are added
  next to it.
- **`auth-strict`**, about 10 a minute per IP, on:
  - `account/token`
  - the refresh-token endpoint (`TokenService`)
  - `account/reset-password`
  - `account/verify-email`
  - `account/confirm-email-change`
  - `account/sign-in-ticket/redeem` (multi-tenant)
- **`email-send`**, about 3 per 15 minutes per normalized email address and about 10 per 15 minutes
  per IP, on `account/forget-password`, `account/resend-verify-email` and `account/signup`.
  - The per-address count applies whether or not an account exists, so the refusal reveals nothing.
  - It is checked in the handler, since the address is only known after the body is read.
- **`upload`**: a token bucket per user on `files/upload`, about 30 a minute.
- **`export`**: about 5 a minute per user on list requests that ask for everything
  (`ListRequestDto.All = true`).
- **`public`**: a generous per-IP limit on anonymous reads.
  - Both templates: `localization/*`.
  - Multi-tenant: `tenants/host` and `tenants/tls-allowed`.
  - User-facing: `seo/resolve`, `seo/robots` and `account/signup-status`. The SEO image and sitemap routes are expensive and stay under the global limit.
- Every limit and window is read from configuration, under `RateLimit:<Policy>:*` (PascalCase, e.g. `RateLimit:AuthStrict:PermitLimit`).
  - The defaults live in code.
  - Under `Testing`, every policy is effectively unlimited unless configuration sets it, as the global
    limit is today. The reason is already written beside it in `Program.cs`.

**Account lockout (both templates)**
- `User` gets `AccessFailedCount` and `LockoutEnd` (a UTC time, or null), with a migration in each
  template.
- Each wrong password on `account/token` adds one to the count.
  - At the threshold (about 5) the account is locked for a back-off that doubles with each further
    lockout: 1, 2, 4, 8 minutes, capped at about 15.
  - While `LockoutEnd` is in the future, `account/token` refuses before checking the password, with
    the new code `accountLockedOut`, its retry time in seconds, and a `Retry-After` header.
- A successful sign-in, a password reset and a confirmed email change each reset the count and clear
  the lockout.
- The threshold, the first back-off and the cap are configuration (`Auth:Lockout:*`), validated on
  start.
- The count is updated without a lost-update race, since two wrong passwords at once must count as two.
- An unknown username or email still runs one password hash against a fixed dummy hash before
  answering `invalidUsernamePassword` or `invalidEmailPassword`. That makes the response time match a
  known account's.
- This applies to platform accounts too, the seeded `admin` included.

**The 429 answer and the web app (both templates)**
- The limiter's `OnRejected` writes the same ProblemDetails shape as every coded error.
  - The code is the new `tooManyRequests`, localized by the API like any other code.
  - It sets `Retry-After` when the limiter knows it.
- `error.429` title and message keys are added, and `error.server.tooManyRequests` and
  `error.server.accountLockedOut` are added in every locale on both sides.
- The base query in `store/api/_app-api.ts` never signs the user out on a 429 from the refresh.
  It returns the refresh's 429, so the request fails with the "too many requests" message and the user
  stays signed in.
- The sign-in form shows the lockout message with the wait time, and the 429 message, in place of a
  generic error.

**Docs and skills**
- `docs/architecture/backend.md` describes the forwarded-headers trust, the policies, the lockout and
  the 429 shape, replacing the `TrustAllProxies` sentence.
- `tool/EasyForNetTool/new-project-agents.md` and `user-facing-agents.md` are updated where they name
  `TrustAllProxies`.
- The `backend-endpoint` skill says how an endpoint opts into a policy.

## Out of scope — do not touch

- A Redis-backed, shared limiter (plan 2.5). Limits stay per API process, and the shipped compose
  runs one.
- Per-plan or per-tenant limits, and storage quotas (plan 2.6).
- An administrator unlock action or a "locked" column on the users screen. Lockouts end on their own.
- Two-factor sign-in.
- Security headers, CSP, deployment and backups (Phase 3).
- The `TenantHostSessionMiddleware` and the session store. Their order in the pipeline stays the same.
- What the sign-in endpoints accept or return, beyond the new lockout and 429 refusals.

## Done when

- `pnpm verify` passes, and the full backend suite passes in both templates.
- Tests cover these cases:
  - **Partition key:** a request through two trusted private proxies, with a public client address
    in `X-Forwarded-For`, is keyed `ip:<client>`. A spoofed leading `X-Forwarded-For` entry is not
    used. A signed-in request is keyed `u:<id>`.
  - **Lockout:**
    - the threshold's wrong passwords lock the account, and the right password is then refused with
      `accountLockedOut` and `Retry-After`;
    - the lock lifts after the back-off;
    - a successful sign-in and a password reset clear the count;
    - an unknown account answers the same code as a wrong password.
  - **Policies:** a test host configured with low limits shows:
    - `account/token` answering 429 `tooManyRequests`, with `Retry-After`, past its per-IP limit;
    - `account/forget-password` answering 429 past its per-address limit, for an existing and an
      unknown address alike;
    - `files/upload` and an `All=true` list answering 429 past theirs.
  - **Web, Vitest:** the base query keeps the user signed in on a 429 from the refresh, and the
    forwarded-headers helper passes `X-Forwarded-For` on.
- Checked by hand in the multi-tenant app locally:
  - five wrong passwords for a throwaway account show the lockout message with a wait time on the
    sign-in screen;
  - with a low `auth-strict` limit, repeated sign-ins show the 429 message, and a signed-in session
    in another tab is not signed out.

## Decisions

- **A lockout shows that the account exists**, since an unknown username is never locked. This is
  accepted: the per-IP `auth-strict` limit makes probing slow, and a locked-out user can see why
  sign-in fails.
- **Default figures:**
  - `auth-strict`: 10 a minute per IP.
  - `email-send`: 3 per 15 minutes per address and 10 per 15 minutes per IP.
  - Lockout: after 5 failures, starting at 1 minute and capped at 15.
  - `upload`: 30 a minute per user.
  - `export`: 5 a minute per user.
  - Every figure can be changed in configuration.
