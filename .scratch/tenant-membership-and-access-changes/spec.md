# Tenant membership and access changes

Status: ready-for-agent

## Problem Statement

Administrators can lose changes, or be told something was saved that was not, when two changes to one account overlap.

- The user screen saves roles from a set it read before waiting for the tenant lock. A member holds {A}; one administrator saves {A, B} from the member screen while another saves {A, C} from the user screen. The member ends up holding {A, B, C}, which neither chose.
- Other overlaps answer with a 500, with a misleading "duplicate value" error, or with a success that names roles the account does not hold.
- A user-screen save that overlaps a password change puts the old password back, because it writes nearly every column of the account from the row it read earlier.

Maintainers have a related problem. The rules behind these changes are spread over their callers:

- Adding an account to a tenant requires the caller to open a transaction, reserve a **seat** and create the account in the right order.
- A member's roles are written by two separate implementations.
- Every endpoint that changes access must remember to end the affected sessions. Nothing checks that it does, and the membership module's documentation says it is unnecessary.

## Solution

- Of two overlapping changes to an account's roles, the later one is refused as a whole and says that somebody else changed the record. Nothing is mixed, and no success is reported for something that was not stored.
- Saving an account changes only what that save changed, so it cannot undo a password change.
- The tenant membership module owns every change to a member's roles in a tenant, and owns adding a new account to a tenant.
- Endpoints go on ending sessions after their change commits. An architecture test fails when one does not, the lookup of a role's holders lives in one place, and the documentation says what really happens.

## User Stories

1. As a tenant administrator, I want overlapping role changes to end in one administrator's complete choice, so that a member never holds a combination nobody chose.
2. As a tenant administrator, I want to be told when my save lost to another change, so that I can look again and decide.
3. As a tenant administrator, I want a refused save to store nothing, including the name and active state, so that I know where the account stands.
4. As a tenant administrator, I want the user screen and the member screen to answer an overlap the same way, so that it does not matter which one I use.
5. As a tenant administrator using the member screen, I want my save refused when a user-screen save overlapped it, so that protection works in both directions.
6. As a tenant administrator, I want the roles reported after a save to be the roles stored, so that I can trust the screen.
7. As a tenant administrator, I want an overlap never to appear as a server error or a duplicate-value error, so that the message tells me what to do.
8. As a platform administrator, I want the same protection for platform accounts and platform roles, so that platform access is never a mixture.
9. As an administrator of a user-facing application, I want the same protection, so that the smaller template is no less safe.
10. As an account holder, I want my new password to survive an administrator editing my name, so that a password I replaced never works again.
11. As an account holder, I want the sessions my password change ended to stay ended when an administrator saves my account, so that changing it protects me.
12. As an account holder, I want other changes made to my account at the same moment to survive an administrator's edit, so that nothing is silently reverted.
13. As an administrator, I want saving an account that somebody has just deleted to be refused clearly, so that I do not see a server error.
14. As an administrator, I want messages about overlaps in my own language, so that I can act on them.
15. As a tenant administrator, I want to rename, re-role and deactivate an account in one save that succeeds or fails as a whole, so that it is never half-applied.
16. As a tenant administrator, I want a save that would remove the last **tenant administrator** to stay refused, so that the tenant can always be administered.
17. As a tenant administrator, I want to leave a member with no roles from the member screen, so that somebody can belong to the tenant without access.
18. As a tenant administrator, I want the user screen to go on requiring at least one role, so that an account is not left without access by accident.
19. As a tenant administrator, I want a new account to get its **membership**, roles and seat together or not at all, so that I never create an account I cannot see.
20. As a tenant administrator, I want two accounts created at once never to share the last seat, so that the plan's limit holds.
21. As a tenant administrator, I want a refused creation to leave no account behind, so that I can reuse the username and email address.
22. As a platform administrator, I want accounts created in platform scope to go on joining no tenant and taking no seat, so that platform accounts stay separate.
23. As a person signing up, I want my account and tenant still created as one act, so that sign-up behaves as it does today.
24. As a tenant administrator, I want a member's sessions in this tenant to end when their roles change or they are removed, so that old access stops at once.
25. As a member of several tenants, I want a change in one tenant to leave my sessions in the others alone, so that I am not signed out needlessly.
26. As an administrator, I want everybody holding a role to lose their old sessions when its permissions change or it is deleted, so that the change takes effect at once.
27. As an administrator, I want a refused change to end no sessions, so that a failed save disturbs nobody.
28. As an administrator, I want sessions still to end after a session store outage, so that an outage does not leave old access in force.
29. As a maintainer, I want one implementation of replacing a member's roles, so that a fix reaches both screens.
30. As a maintainer, I want adding a new account to a tenant to be one call, so that I need not know the order of transaction, lock and seat.
31. As a maintainer, I want creating an account never to write a membership as a side effect of the current scope, so that the code says what it does.
32. As a maintainer, I want an architecture test to fail when an access change does not end sessions, so that a new endpoint cannot forget.
33. As a maintainer, I want each exemption from that test to carry its reason, so that I can judge whether it still holds.
34. As a maintainer, I want to end the sessions of a role's holders without writing the lookup, so that it cannot differ between endpoints.
35. As a maintainer, I want the membership module's documentation to say who ends sessions, so that I do not leave a revocation out because of it.
36. As a maintainer, I want the unused operation that removes a role without a lock or revocation gone, so that nobody starts using it.
37. As a developer generating a project, I want both templates to follow the same rules, so that what I learn in one holds in the other.

## Implementation Decisions

### Order of work

- The two faults come first, each as its own ticket: the password fault, then the role fault. Each can be tested and shipped alone.
- The refactors follow: adding a new account to a tenant, then the session work.
- The password fault, the role fault, the concurrency error mapping, the role-holder operation, the revocation architecture test and the unused operation's removal apply to both templates. Everything about memberships and seats is multi-tenant only. The templates share no code, so each shared change is made twice.
- No schema change and no migration.

### Password fault

- Updating an account writes only the columns that the operation changed on it, rather than marking every column. The lockout columns stay excluded as they are now.
- Password reset, email verification, password change and the seeder use the same update and must go on storing what they set.

### Role fault

- The later of two overlapping changes is refused with the existing `concurrentModification` code, status 400, and stores nothing. This matches the member screen.
- The user update notes the roles the account held in the acted-in scope when the request began. Under the lock it reads them again and refuses when the two sets differ. The roles to add and remove are worked out from the set read under the lock.
- Inside a tenant the lock is the tenant's row, taken by the tenant administration guard as now. In platform scope and in user-facing it is the account's own row. In multi-tenant that row is always locked after any tenant rows, never before, because the opposite order can deadlock.
- A successful user-screen role change in a tenant also writes the membership row. Its existing concurrency token then makes an overlapping member-screen save lose.
- There is no version token on the account row: each sign-in writes that row and would cause false refusals.
- The tenant membership module gains a role replacement that runs inside a change already under way. It takes the roles the caller first saw, fails when no transaction is open, and reports one of three outcomes: applied, not a member, or changed meanwhile. The existing replacement, which opens its own guarded change, shares its implementation.
- The user update stays one change made through the tenant administration guard, covering profile, active state and roles. A refusal raised inside it rolls back all of them and leaves nothing tracked that a later save could write.
- A membership removed while the save was waiting is answered as a missing account, as the member screen does.
- Replacing platform roles stays in the identity feature, because those roles belong to no tenant.
- Any optimistic concurrency failure that reaches the global exception handling is answered with 400 `concurrentModification`, localized like other coded errors, instead of 500. User-facing already ships the text in every language and gains the error code.
- The rule on empty role sets is intended and does not change: the user endpoints require at least one role and the member endpoints allow none. It is each endpoint's own validation; the shared implementation accepts an empty set.
- The unused operation that removes one role from an account is deleted. The one that assigns a role stays for the seeder.

### Adding a new account to a tenant

- No new module. The tenant membership module is deepened with one operation that adds a new account: it opens the transaction, locks the tenant, checks the seat, runs the account creation passed in by the caller, writes the membership and commits.
- The creation is passed in so that the identity feature's account type stays out of the tenancy feature, as the tenant administration guard already does.
- Reserving a seat leaves the module's interface.
- Creating an account only creates an account. It no longer writes a membership when a tenant scope happens to be active.
- Creating a tenant keeps writing its first member itself, because that is part of creating the tenant and joins the transaction sign-up opens. The seeder's direct membership also stays.

### Sessions

- Endpoints go on revoking after their change has committed, through the existing "now or later" operation. No module owns both a change and its revocation: revocation must follow the outermost commit, which an operation joining a caller's transaction cannot see.
- The session revocation module gains one operation that ends the sessions of a role's holders, in the role's own scope in multi-tenant and everywhere in user-facing. It looks the holders up when it runs, which is after the commit. Like the module's other operations it can be stored and retried as a background job. Changing a role's permissions and deleting a role both use it, and their own lookups go.
- The holders of a deleted role must still be found, so the lookup does not depend on the role being live.
- The membership module's documentation is corrected for replacing roles and for removing a member. A session keeps the grants it was created with; the caller ends the member's sessions in that tenant once the change has committed.
- An architecture test in each template reads the source files. A file that makes an access change must revoke, or be listed as exempt with its reason; an exemption that no longer applies fails the test. Access changes are:
  - an account's active state, credentials or deletion
  - role assignments, a role's permissions or a role's deletion
  - a membership (multi-tenant)
  - a tenant's status, plan or identifier, its deletion, and its or its edition's feature values (multi-tenant)
- The test works per file. It does not see a missing revocation beside a correct one in the same file, and that limit is accepted and documented on it.
- The architecture documents, the coding standard on revocation and the affected skills are updated where they describe what changed.

### Kept as they are

- The tenant administration guard and the tenant lock keep their interfaces and roles.

## Testing Decisions

- A good test states what a caller can observe: the status and code, the roles stored, which password signs in, which sessions still work. It does not assert which internal operation ran.
- The main seam is the HTTP endpoints, through the typed test client. No new seam is added.
- Overlaps are made deterministic. A second database connection takes the lock, the request is started and seen to be waiting, the competing change is committed, and the request then finishes. Waiting is observed from a connection with no open transaction, because PostgreSQL's activity view can stay fixed inside one. Racing two requests and hoping they meet is not enough.
- In user-facing and in platform scope, the lock held is the account's row.
- Role fault cases, each asserting that nothing of the refused save was stored and no session ended:
  - a role added by the other change, and a different one added by this save
  - a role removed by the other change that this save also removes
  - a role added by the other change that this save also adds
  - a role removed by the other change that this save keeps
  - a user-screen save that overlaps a member-screen save and wins, where the member screen is refused
  - a membership removed meanwhile
- Password fault: an account update overlapping a password change leaves the new password signing in and the old one refused. Email verification, reset and password change still store what they set.
- Concurrency failures: an update of an account deleted meanwhile answers without a 500.
- Adding an account: the last seat is given once under two overlapping creations; a refused creation leaves no account; platform-scope creation writes no membership. The existing seat limit and user creation tests carry over.
- The role-holder operation is tested at the session revocation module's own interface, including a deleted role, a holder's sessions in another tenant, and a retry after an outage.
- Each architecture test has its own table of source samples that must and must not count as an access change.
- Prior art: the tenant concurrency tests, the last-administrator tests, the user session revocation tests, the session revocation service and outage tests, the seat limit tests, and the tenant administration architecture test.

## Out of Scope

- Forms left open. If one administrator opens a form, another changes the roles, and the first saves later, the later complete set is stored. Catching that needs a version sent to the browser and back on both screens.
- Changing whether an empty role set is allowed.
- Session establishment: sign-in, renewal and switching tenant.
- A module that owns both an access change and its revocation.
- Changes to the tenant administration guard's or the tenant lock's interface.
- Overlapping changes to a role's own permissions. The endpoint has a similar read-then-write shape but was not examined here.

## Further Notes

- **Evidence.** The role and password faults were reproduced in multi-tenant with a temporary test, since deleted. The password run replaced only the stored hash; that the security stamp is restored too follows from the same code. The platform-scope and user-facing faults come from reading the code, so their tickets start with a failing test.
- **Dependency on the session establishment work.** A separate thread covers it. Both rely on the same contract: a change commits, then revokes, and a session being created meanwhile re-reads the security stamp and its grants after it is stored. The password fault matters to it, because a stale account save can restore an old stamp. Neither piece of work blocks the other, but whichever lands second should check that contract, the revocation module and the architecture test's exemptions.
- **Glossary.** "Membership" and "Seat" were added with this spec.
- No decision here warranted an ADR: each is easy to reverse.
