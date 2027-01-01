# 01: Multi-tenant: the guard and menus follow one screen-access rule

**What to build:** In the multi-tenant web app, one tested module decides whether an account may open a screen and where it goes if not. The root guard follows its answer, and the sidebar, search and breadcrumbs offer only what the guard would let open. A **wrong-scope screen** lands on the dashboard, an ordinary account with no usable tenant goes to the tenant picker, and a missing permission leads to `/unauthorized`, checked in the order the spec gives.

Read `../spec.md` first: it holds the interface, the decisions and what is out of scope. The user-facing template is ticket 02.

**Blocked by:** None (can start immediately)

**Status:** ready-for-agent

- [x] Inside a tenant, a tenant's update screen lands on the dashboard, for an ordinary member and for a platform account.
- [x] An ordinary account with no usable tenant goes to the tenant picker from every tenancy screen, whether its session names no tenant or its tenant was lost.
- [x] Every other destination is as it was before the change, platform accounts in no tenant included.
- [x] The guard, sidebar, search and breadcrumbs all use the `screen-access` module, and none of them assembles the lookup itself.
- [x] With nobody signed in, the module gives no redirect and the menus offer nothing.
- [x] Redirects keep the reader's language, and the dashboard in a non-default language has no trailing slash.
- [x] A table test covers the six account kinds in the spec, the order when two reasons apply, and paths containing `{id}`.
- [x] The tenant picker's test no longer checks the guard by reading its source; its other checks still pass.
- [x] An agreement test fails when a search entry or registered screen is missing from the menu entries, when a menu entry is neither registered nor listed as needing no permission, when a permission's scope is not listed, or when a screen's availability contradicts that scope.
- [x] The shared utilities no longer export the lower-level scope rules that only the module uses.
- [x] The shared skills and the multi-tenant architecture document describe the module. The template-maintenance skill names any new marked example region; ticket 02 may edit the same sentence.
- [x] `pnpm verify --autostart` and the generator's tests pass, and the browser checks in the spec were done.
