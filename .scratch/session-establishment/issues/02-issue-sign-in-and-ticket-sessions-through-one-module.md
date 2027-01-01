# 02: Issue sign-in and ticket sessions through one module

Spec: `../spec.md`, "The session issuer" and "Audit". ADR 0001. Multi-tenant template only.

**What to build:** signing in and redeeming a sign-in ticket each ask the session issuer for a session and get back the stored session with its token pair. The issuer does the whole protocol. Clients see the same responses, with two fixes: sign-in sets each cookie once, and a refused sign-in sets none.

The old path stays beside the new one for renewal, switch and exit, which ticket 03 moves. Both read and write the same refresh rows, so a session issued the new way must renew and switch the old way.

**Blocked by:** None (can start immediately)

**Status:** ready-for-agent

- [ ] The issuer has the one issuing method the spec describes: a proven account, a scope, and optionally a replaced session. It takes no flag or "kind" argument. The pieces the old path still needs stay until ticket 03.
- [ ] It follows the spec's seven steps in order, and refuses only with `emailNotVerified` (400) and `sessionAccessChanged` (401).
- [ ] Sign-in and ticket redemption use it. Neither checks the email rule, records anything in the request's item bag, or writes a cookie itself.
- [ ] Each keeps its own proof, host rules, error codes and audit entries, including the entry for a refused sign-in.
- [ ] New test: a sign-in sets the auth cookie and the refresh-token cookie exactly once each.
- [ ] New test: a sign-in withdrawn because the account's access changed answers 401 and sets neither cookie.
- [ ] The sign-in JSON, token claims and lifetimes are unchanged.
- [ ] The existing sign-in, ticket, issuance-race, store-outage, settings and audit suites pass with their expectations unchanged.
- [ ] `pnpm verify --autostart` passes, and signing in was checked in the browser.
