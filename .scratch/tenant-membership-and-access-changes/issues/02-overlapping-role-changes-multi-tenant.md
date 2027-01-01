# 02: Overlapping role changes are refused whole, multi-tenant

**What to build:** When two administrators change one account's roles at once, the later save is refused with `concurrentModification` (400) and stores nothing: no roles, no name, no active state. It works the same from the user screen and the member screen, inside a tenant and in platform scope. Other optimistic concurrency failures get the same answer instead of a 500.

**Blocked by:** 01 (An account save no longer undoes a password change)

**Status:** ready-for-agent

- [ ] Inside a tenant, a user-screen save that waited behind a member-screen save is refused, stores nothing and ends no session when the other change: added a different role; removed a role this save also removes; added a role this save also adds; removed a role this save keeps.
- [ ] A member-screen save that overlapped a successful user-screen role change is refused.
- [ ] A membership removed while the user-screen save waited is answered as a missing account.
- [ ] In platform scope, two overlapping saves of a platform account's roles never store a mixture; the later is refused. The test fails before the fix.
- [ ] The account's row is locked only after any tenant rows.
- [ ] Replacing a member's roles has one implementation, used by both screens. The version that runs inside a change under way fails when no transaction is open.
- [ ] Profile, active state and roles stay one guarded change; removing the last tenant administrator is still refused.
- [ ] Any optimistic concurrency failure reaching the global exception handling answers 400 `concurrentModification`, localized. Updating an account deleted meanwhile does not answer 500.
- [ ] The user endpoints still require at least one role and the member endpoints still allow none.
- [ ] The unused operation that removes one role from an account is gone.
- [ ] No migration is added.
- [ ] `pnpm verify --autostart` passes.

## Notes

Overlap tests are deterministic: a second connection holds the lock, the request is seen waiting, the competing change commits, the request finishes. Look for the waiting request from a connection with no open transaction, because PostgreSQL's activity view can stay fixed inside one.

Spec: `.scratch/tenant-membership-and-access-changes/spec.md`
