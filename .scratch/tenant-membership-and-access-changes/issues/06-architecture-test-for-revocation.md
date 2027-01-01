# 06: An access change that ends no sessions fails the build

**What to build:** A developer who adds an access change and forgets to end the affected sessions gets a failing architecture test that names the file, in both templates.

**Blocked by:** 04 (Adding a new account to a tenant is one operation), 05 (Ending the sessions of a role's holders is one operation)

**Status:** ready-for-agent

- [ ] In each template the test fails for a file that makes an access change and neither revokes nor is listed as exempt.
- [ ] Access changes in both templates: an account's active state, credentials or deletion; role assignments; a role's permissions or deletion.
- [ ] Also in multi-tenant: a membership; a tenant's status, plan, identifier or deletion; the feature values of a tenant or an edition.
- [ ] Every exemption states its reason, and one that no longer applies fails the test.
- [ ] A table of source samples shows what counts as an access change and what does not.
- [ ] The test's documentation says that it works per file, and so does not see a missing revocation beside a correct one.
- [ ] Removing the revocation from an existing endpoint makes the test fail (checked by hand, then restored).
- [ ] The coding standard, each template's architecture document and the affected skills describe the test, the role-holder operation and adding a new account.
- [ ] `pnpm verify --autostart` passes.

## Notes

Modelled on the tenant administration architecture test. If the session establishment work has landed, check the exemptions against it.

Spec: `.scratch/tenant-membership-and-access-changes/spec.md`
