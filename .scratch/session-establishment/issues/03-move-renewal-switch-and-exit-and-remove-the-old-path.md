# 03: Move renewal, switch and exit to the module, and remove the old path

Spec: `../spec.md`, "Renewal", "Switch and exit", "What is removed" and "Documentation". ADR 0001. Multi-tenant template only.

**What to build:** every session in the multi-tenant template is issued by the session issuer. Renewal is an ordinary endpoint that clients cannot tell from the old one, except that a refused renewal now also ends the session it came from.

**Blocked by:** 01 (End the replaced session's refresh token on switch and exit), 02 (Issue sign-in and ticket sessions through one module)

**Status:** ready-for-agent

- [x] Renewal keeps its route, request, response and strict rate limit, and still takes the refresh token from the body or the cookie.
- [x] Renewal works out the acting tenant from the recorded tenant and passes both, so the refresh row keeps the recorded tenant when the session may not act in it.
- [x] Any refusal after the refresh row is consumed ends the replaced session: missing or inactive account, changed stamp, unverified email. The renewal endpoint does this, not the issuer.
- [x] New tests: after a renewal refused for an unverified email, and one refused for an inactive account, the old access token is refused.
- [x] A renewal refused for an unverified email still answers 400 `emailNotVerified`. Its field name is now the general one.
- [x] The reissue method stays as a thin adapter that speaks in ids: it loads the account and the current session, calls the issuer, and writes the "left" and "entered" entries.
- [x] A switch or exit whose current session is already gone is refused with `sessionAccessChanged` before anything is issued.
- [x] New test: a switch refused for an unverified email leaves the caller's session working and renewable.
- [x] A test covers a renewal dropping a tenant and a later renewal returning to it. It changes the membership or tenant without the API endpoints, which would end the session.
- [x] Gone: the refresh-token service subclass, its pre-processor, and all five item keys. Everything on the issuer except its one method is private. The refresh-token cookie's name lives in Core, and Core imports no endpoint type.
- [x] The existing switch, renewal, security-stamp, issuance-race, store-outage, rate-limit, cross-origin, settings and audit suites pass with their expectations unchanged.
- [x] The template's architecture document, the multi-tenancy skill and the lesson on ending a session describe the new shape.
- [x] `pnpm verify --autostart` passes, and a session was seen to renew in the browser.
