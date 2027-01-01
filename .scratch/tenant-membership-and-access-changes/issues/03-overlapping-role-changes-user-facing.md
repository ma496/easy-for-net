# 03: Overlapping role changes are refused whole, user-facing

**What to build:** In a user-facing application, when two administrators save one account's roles at once, the later save is refused with `concurrentModification` (400) and stores nothing. Other optimistic concurrency failures get the same answer instead of a 500.

**Blocked by:** 01 (An account save no longer undoes a password change)

**Status:** ready-for-agent

- [ ] Two overlapping saves of one account's roles never store a mixture: the later is refused, stores nothing (name and active state included) and ends no session. The test fails before the fix.
- [ ] The same holds when the other change removed a role this save keeps or also removes, or added a role this save also adds.
- [ ] The roles are compared, and the difference worked out, under a lock on the account's row.
- [ ] The error code exists and is answered in the caller's language; the text already ships in every language.
- [ ] Any optimistic concurrency failure reaching the global exception handling answers 400 `concurrentModification`. Updating an account deleted meanwhile does not answer 500.
- [ ] The user endpoints still require at least one role.
- [ ] The unused operation that removes one role from an account is gone.
- [ ] No migration is added.
- [ ] `pnpm verify --autostart` passes.

## Notes

The fault here was found by reading the code, not reproduced. Hold the account's row on a second connection to make the overlap deterministic, and look for the waiting request from a connection with no open transaction.

Spec: `.scratch/tenant-membership-and-access-changes/spec.md`
