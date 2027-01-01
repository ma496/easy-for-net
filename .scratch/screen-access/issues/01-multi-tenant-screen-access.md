# 01: Multi-tenant: the guard and menus follow one screen-access rule

**What to build:** In the multi-tenant web app, one tested module decides whether an account may open a screen and where it goes if not. The root guard follows its answer, and the sidebar, search and breadcrumbs offer only what the guard would let open. A **wrong-scope screen** lands on the dashboard, an ordinary account with no usable tenant goes to the tenant picker, and a missing permission leads to `/unauthorized`, checked in the order the spec gives.

Read `../spec.md` first: it holds the interface, the decisions and what is out of scope. The user-facing template is ticket 02.

**Blocked by:** None (can start immediately)

**Status:** ready-for-agent

- [ ] Inside a tenant, a tenant's update screen lands on the dashboard, for an ordinary member and for a platform account.
- [ ] An ordinary account with no usable tenant goes to the tenant picker from every tenancy screen, whether its session names no tenant or its tenant was lost.
- [ ] Every other destination is as it was before the change, platform accounts in no tenant included.
- [ ] The guard, sidebar, search and breadcrumbs all use the `screen-access` module, and none of them assembles the lookup itself.
- [ ] With nobody signed in, the module gives no redirect and the menus offer nothing.
- [ ] Redirects keep the reader's language, and the dashboard in a non-default language has no trailing slash.
- [ ] A table test covers the six account kinds in the spec, the order when two reasons apply, and paths containing `{id}`.
- [ ] The tenant picker's test no longer checks the guard by reading its source; its other checks still pass.
- [ ] An agreement test fails when a search entry or registered screen is missing from the menu entries, when a menu entry is neither registered nor listed as needing no permission, when a permission's scope is not listed, or when a screen's availability contradicts that scope.
- [ ] The shared utilities no longer export the lower-level scope rules that only the module uses.
- [ ] The shared skills and the multi-tenant architecture document describe the module. The template-maintenance skill names any new marked example region; ticket 02 may edit the same sentence.
- [ ] `pnpm verify --autostart` and the generator's tests pass, and the browser checks in the spec were done.
