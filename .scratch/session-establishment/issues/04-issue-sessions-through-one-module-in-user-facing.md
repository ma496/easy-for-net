# 04: Issue sessions through one module in the user-facing template

Spec: `../spec.md`, "The user-facing template". ADR 0001. Follow the shape ticket 03 left in the multi-tenant template.

**What to build:** the user-facing template issues sessions the same way, for sign-in and renewal. It has no tenants and no switch, so the issuer takes a proven account and optionally a replaced session, with no scope.

**Blocked by:** 03 (Move renewal, switch and exit to the module, and remove the old path)

**Status:** ready-for-agent

- [x] Sign-in and renewal use the issuer's one method. The email rule is written once, inside it.
- [x] Renewal is an ordinary endpoint with the same route, request, response and strict rate limit, from the body or the cookie.
- [x] New test: a sign-in sets each cookie exactly once.
- [x] New test: a sign-in withdrawn because access changed sets neither cookie.
- [x] New tests: after a renewal refused for an unverified email, and one refused for an inactive account, the old access token is refused.
- [x] The three oddities were found here by reading, not by running. If a new test passes on the old code, say so when reporting the work.
- [x] Gone: the refresh-token service subclass, its pre-processor and its item keys. The refresh-token cookie's name lives in Core.
- [x] Existing suites pass with their expectations unchanged.
- [x] The template's architecture document describes the new shape.
- [x] `pnpm verify --autostart` passes, and signing in and a renewal were checked in the browser.
