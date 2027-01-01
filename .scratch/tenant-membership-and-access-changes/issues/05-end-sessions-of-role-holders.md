# 05: Ending the sessions of a role's holders is one operation

**What to build:** Changing a role's permissions, or deleting a role, ends the sessions of everybody who holds it through one operation of the session revocation module, in both templates. The endpoints no longer look the holders up. The tenant membership module's documentation says what really happens to a member's sessions.

**Blocked by:** 02 (Overlapping role changes are refused whole, multi-tenant), 03 (Overlapping role changes are refused whole, user-facing)

**Status:** ready-for-agent

- [ ] In each template both role endpoints use the operation, and neither queries the holders itself.
- [ ] The holders are read when the operation runs, after the change has committed, and are found for a deleted role too.
- [ ] In multi-tenant only the sessions in the role's own scope end; a holder's sessions elsewhere go on working. In user-facing every session of each holder ends.
- [ ] After a session store outage, the stored job ends the holders' sessions.
- [ ] The operation refuses to run inside an open transaction, like the others.
- [ ] Resubmitting the permissions a role already holds still ends no session, nor does a refused change.
- [ ] The documentation on replacing a member's roles and on removing a member says that a session keeps the grants it was created with, and that the caller ends the member's sessions in that tenant after the commit.
- [ ] `pnpm verify --autostart` passes.

## Notes

Blocked by 02 and 03 because the faults are to be fixed before any refactoring; the code itself does not depend on them.

Spec: `.scratch/tenant-membership-and-access-changes/spec.md`
