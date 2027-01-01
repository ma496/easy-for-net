# 04: Adding a new account to a tenant is one operation

**What to build:** Creating an account from inside a tenant stores the account, its membership, its roles and its seat together or not at all, through one operation of the tenant membership module. Callers no longer order the transaction, the lock and the seat themselves. Multi-tenant only.

**Blocked by:** 02 (Overlapping role changes are refused whole, multi-tenant)

**Status:** ready-for-agent

- [ ] Two overlapping creations never share the last seat: one succeeds and the other is refused with `featureLimitExceeded`.
- [ ] A refused creation leaves no account, membership or role behind, and its username and email address can be used again.
- [ ] The operation opens the transaction, locks the tenant, checks the seat, runs the account creation the caller passes in, writes the membership and commits. No account type of the identity feature is named in the tenancy feature.
- [ ] Reserving a seat is no longer on the module's interface.
- [ ] Creating an account never writes a membership by itself, whatever scope is active.
- [ ] An account created in platform scope joins no tenant and takes no seat.
- [ ] Sign-up, creating a tenant and the seeder behave as before.
- [ ] `pnpm verify --autostart` passes.

## Notes

Creating a tenant goes on writing its first member itself.

Spec: `.scratch/tenant-membership-and-access-changes/spec.md`
