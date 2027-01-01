# Session establishment has one home

Status: ready-for-agent

## Problem Statement

Four places issue a session: sign-in, sign-in ticket redemption, renewal, and the reissue behind tenant switch and
exit. Each repeats the same ordered protocol by hand: check the email-verification rule, store the session, pass it
along through the request's item bag, sign the cookie, ask for a token pair, write the cookies. A maintainer who adds
or changes an issuance point must know the order, five item keys and four copies of one rule, and Core depends on an
endpoint type to do it.

One fault already came from this. After a tenant switch or exit, a client that keeps its tokens outside cookies can
still redeem its old refresh token, and gets a working session in the tenant it left. This was confirmed by running
it, for both switch and exit. The replaced pair is looked up only through the refresh-token cookie, although the
replaced session's id is known. The published contract of the reissue promises the opposite. The web app calls
neither endpoint, so the clients affected are the ones the endpoints exist for.

Three smaller oddities were also seen in a run of the multi-tenant template:

- a. Sign-in sets the refresh-token cookie twice.
- b. A sign-in refused with `sessionAccessChanged` still sets an auth cookie, naming a session already withdrawn.
- c. A renewal refused for an unverified email spends the refresh token but leaves the old access token working.

## Solution

Fix the fault first, on its own. Then make the existing session issuer the one module that issues a session from
start to finish: given an account its caller has proven and a scope, it issues or replaces the session and returns it
with its token pair. Callers keep their own proof, host rules, error codes and audit entries.

Nothing else changes for clients except the three oddities, which are fixed, and one field name in an error body.

## User Stories

1. As a bearer client, I want my old refresh token refused after I switch tenant, so that a leaked old token cannot reach the tenant I left.
2. As a platform account using a bearer client, I want my old refresh token refused after I exit a tenant, so that leaving really ends my access there.
3. As a cookie client, I want a switch or exit to keep revoking the pair it replaces, so that nothing I had is lost.
4. As an account signed in on several devices, I want a switch or exit on one to leave the others alone, so that I am not signed out elsewhere.
5. As an account holder, I want a switch refused for an unverified email to leave my session as it was, so that I can go on working where I am.
6. As an account holder, I want a switch made from an already ended session refused with `sessionAccessChanged`, so that a revoked session cannot start a new one.
7. As an account holder, I want sign-in to keep its responses, cookies, lockout and error codes, so that existing clients work unchanged.
8. As an account holder, I want sign-in to set each cookie once, so that the response is unambiguous.
9. As an account holder whose sign-in is refused, I want no auth cookie set, so that my browser does not hold one for a session that does not exist.
10. As a visitor redeeming a sign-in ticket, I want the same pair and cookies as a password sign-in, so that moving between tenant hosts keeps working.
11. As an account holder, I want renewal to keep its route, request, response and rate limit, so that no client needs a change.
12. As a browser user, I want renewal to keep reading the refresh token from my cookie, so that my session survives an expired access token.
13. As a bearer client, I want renewal to keep accepting the refresh token in the body, so that I can renew without cookies.
14. As an account holder, I want a refresh token usable exactly once, so that a replayed one is refused.
15. As an account holder whose session outlived its right to act in a tenant, I want renewal to keep me signed in with no acting tenant, so that I can choose another.
16. As that account holder, I want a later renewal to return me to the tenant once I may act there again, so that I need not sign in again.
17. As a security-minded operator, I want a renewal refused for any account reason to end the session it came from, so that its access token stops working at once.
18. As an account holder who changed their password, I want old refresh tokens refused, so that an intruder is locked out.
19. As an administrator, I want a session issued while I am changing its access to be refused and withdrawn, so that no session keeps old permissions.
20. As an administrator, I want the email-verification setting applied at every way into a scope, so that none of them is a way around it.
21. As an auditor, I want sign-ins, ticket redemptions and tenant entries and exits recorded as today, so that the log stays complete.
22. As an auditor, I want renewals and withdrawn issuances to stay out of the log of successful entries, so that it shows only what stood.
23. As an account holder, I want a session store outage to answer 503 as it does today, so that it is not mistaken for a refusal.
24. As a maintainer, I want one place that issues sessions, so that a change to the protocol is made once.
25. As a maintainer, I want the order of the steps hidden behind one method, so that a new issuance point cannot get it wrong.
26. As a maintainer, I want the email rule written once per template, so that its copies cannot drift.
27. As a maintainer, I want no session state passed through the request's item bag, so that what issuance needs is visible in its parameters.
28. As a maintainer, I want Core free of endpoint types, so that the dependency runs one way.
29. As a maintainer of the tenancy feature, I want to reissue a session by speaking in ids, so that Identity's types stay inside Identity.
30. As a maintainer of both templates, I want them to issue sessions the same way, so that a fix to one carries to the other.
31. As a developer of a generated project, I want the docs and skills to describe the issuer as it is, so that my agent adds issuance points correctly.

## Implementation Decisions

### The fault, as the first ticket

- Switch and exit revoke the replaced pair by the account and the caller's session id, as sign-out already does. The cookie lookup is removed.
- The replaced pair is deleted before the replaced session's store record: the order every path that ends a session keeps.
- The private remark that admits the gap is removed; the published contract becomes true.
- This ticket does not depend on the rest and can ship alone.

### The session issuer

- The existing session issuer is deepened. No second module is added beside it.
- It has one method: issue a session for an account, in a scope, optionally replacing a session. It returns the stored session and its token pair.
  - **Account**: already proven by the caller. Password, ticket, membership, suspension, host and active-account checks stay with callers.
  - **Scope**: the acting tenant, or none, and its normalized identifier. A caller may also give a recorded tenant when it differs; only renewal does. Otherwise the acting tenant is recorded.
  - **Replaced session**: its id and the security stamp that authorized this issuance. When it is left out, the account's own stamp is used. Its id may be absent, for a refresh row that names no session; there is then nothing to end.
- It takes no flag or "kind" argument. A future caller that seems to need one should keep that difference on its own side.
- The steps, in order:
  1. Apply the email-verification rule of the scope the session will act in. A refusal leaves everything as it was.
  2. Read the grants and store the new session.
  3. End the replaced session: its refresh rows, then its store record. This is not cancellable.
  4. Sign the access token and generate the refresh token, with the same claims, signing settings and lifetimes as today.
  5. Save the refresh row with the recorded tenant, the new session id and the authorizing stamp.
  6. Read the account's stamp and the session's grants again. If either has changed, withdraw the row and the session and refuse. If a step fails here, withdraw the session and rethrow.
  7. Write the auth cookie and the refresh-token cookie, once each.
- It refuses with only two codes: `emailNotVerified` (400) and `sessionAccessChanged` (401). Both are raised the way coded errors are today, so callers that catch refusals to audit them still do.
- The check in step 6, and every other helper, is private to it.
- The name of the refresh-token cookie moves to Core, where the issuer, the renewal endpoint, sign-out and the middlewares read it.

### Renewal

- Renewal becomes an ordinary anonymous endpoint at the same route, with the same request, response and strict rate limit. The FastEndpoints refresh-token service is no longer subclassed; see ADR 0001.
- It recovers the refresh token from the cookie as today, consumes the refresh row, and checks that the account exists, is active and still has the row's stamp.
- It works out the acting tenant from the recorded one, and passes both.
- It ends the replaced session on any refusal after the row is consumed: missing or inactive account, changed stamp, or unverified email. This belongs to renewal and not to the issuer, because a switch refused by the same email rule must leave the old session alone.
- A refusal for an unverified email now names the general error field and not `userId`. Status and code are unchanged. The web app's refresh handling does not read the field name.
- The expiry values of FastEndpoints' token response cannot be set from outside its assembly, so the issuer returns a pair type of its own. The JSON sent to clients does not change.

### Switch and exit

- The reissue method on the contract the tenancy feature uses stays, as a thin adapter that speaks in ids. It loads the account and the caller's current session, calls the issuer, and writes the "left" and "entered" audit entries.
- When the caller's current session is already gone, it refuses with `sessionAccessChanged` before issuing anything. This replaces recording a random stamp that no account holds.

### Audit

- Callers write their own entries, after the issuer returns. Renewal writes none.

### The user-facing template

- It gets the same change, as the last ticket: the same issuer without the scope, the same plain renewal endpoint, and the same three oddities fixed (found there by reading, not by running).
- The switch fault does not exist there.

### What is removed

- The refresh-token service subclass, its pre-processor, and all five item keys it used.

### Documentation

- Update both templates' architecture documents, the multi-tenancy skill, and the lesson on ending a session, which tells readers to record the session before asking for a pair.

## Testing Decisions

- A good test here sends HTTP requests and looks at what a client or the stores can see: statuses, codes, cookies, whether a token still works. It does not know how issuance is arranged.
- One seam: the API's endpoints, through the existing integration suites. The issuer gets no unit tests of its own.
- The existing sign-in, ticket, switch, renewal, security-stamp, issuance-race, store-outage, rate-limit, cross-origin, settings and audit suites are the safety net for the refactor. Their expectations should not need to change; one that does is a behaviour change to question.
- New tests with the fault's fix:
  - After a switch, and after an exit, by a client that handles no cookies: the old access token and the old refresh token are both refused.
  - The account's session on another device still works and renews afterwards.
- New tests with the refactor, in each template:
  - Sign-in sets each cookie exactly once.
  - A sign-in withdrawn because access changed sets no auth or refresh-token cookie.
  - After a renewal refused for an unverified email, and one refused for an inactive account, the old access token is refused.
- New test with the multi-tenant refactor: a switch refused for an unverified email leaves the caller's session working and renewable.
- Renewal dropping a tenant and a later renewal returning to it: the first half is covered by the switch suite. Add the second half if it is missing, because it is what the recorded tenant is for. The test must change the membership or the tenant directly in the database: suspending a tenant or removing a member through the API ends the sessions outright, so they never reach a renewal.
- Prior art: the session-revocation test base asserts that a session has ended or is alive; the store-fault fake changes an account in the middle of an issuance; the settings overlay turns the email rule on for one request.

## Out of Scope

- Tenant membership, and which sessions end when access changes. A separate thread covers them.
- A renewal running at the same moment as a switch. By reading, it can still leave a second session in the tenant being left. It was not reproduced.
- Sign-out, and a shared home for ending a session.
- Renaming "active tenant" to "acting tenant" in existing code.
- Any change to the web apps.

## Further Notes

- The work is split into four tickets in `issues/`. 01 (the fault) and 02 (sign-in and tickets) can start at once; 03 needs both; 04 (user-facing) needs 03.
- **Dependency:** the tenant membership thread is likely to touch the same contract the reissue sits on, and the same question of whether an account may act in a tenant, which renewal and the issuer's final check both ask. Whichever lands second should rebase on the first. Neither needs the other to start.
- The case against this work was that callers differ in proof, refusal codes, stamp source and audit entries. The design answers it by leaving all four with the callers; the stamp is the one that reaches the issuer, as a value.
- The product has no production data as of December 2026, so refresh rows need no migration. There is no schema change.
- Terms are in `GLOSSARY.md`: session, acting tenant, recorded tenant, renewal.
