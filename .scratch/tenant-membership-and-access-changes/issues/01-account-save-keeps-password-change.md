# 01: An account save no longer undoes a password change

**What to build:** An administrator who edits an account while its holder changes the password no longer puts the old password back. Saving an account writes only what that save changed, in both templates. Today it writes nearly every column from the row it read earlier, so an overlapping save restores the old password hash and, by the same code, the old security stamp.

**Blocked by:** None (can start immediately)

**Status:** ready-for-agent

- [ ] In each template, a test overlaps an account update with a password change: the new password signs in, the old one is refused, and the administrator's edit is stored. It fails before the fix.
- [ ] The security stamp set by the password change survives the overlapping save.
- [ ] The lockout columns are still never written by an account save.
- [ ] Password change, password reset, email verification and the seeder still store what they set.
- [ ] Deactivating an account still renews its security stamp and ends its sessions.
- [ ] `pnpm verify --autostart` passes.

## Notes

The overlap was reproduced in multi-tenant by holding the tenant lock on a second connection while the update waited. User-facing takes no such lock, so its test needs another deterministic way to change the password between the read and the save.

Spec: `.scratch/tenant-membership-and-access-changes/spec.md`
