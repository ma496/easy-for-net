# 02: User-facing: the menus follow the guard's rule

**What to build:** In the user-facing web app, the sidebar, search and breadcrumbs offer a screen only when the guard would let the account open it, so the rule that every admin screen needs `Admin.Access` applies to them too. The guard's own redirects do not change.

Read `../spec.md` first: it holds the interface, the decisions and what is out of scope. The multi-tenant template is ticket 01; the templates share no code.

**Blocked by:** None (can start immediately)

**Status:** ready-for-agent

- [ ] The guard's decision and its tests live in a `screen-access` module among the shared utilities, with the same name, inputs and destinations, and no copy is left behind.
- [ ] The three menus use the module's `canOpenScreen`, and none of them assembles the lookup itself.
- [ ] An account without `Admin.Access` is offered no admin screen, including those no registry entry names, such as notifications. A test covers this.
- [ ] With nobody signed in, the menus offer nothing.
- [ ] The existing guard test cases pass with only their import changed.
- [ ] For an account with `Admin.Access`, the sidebar, search and breadcrumbs look the same as before, checked in the browser.
- [ ] An agreement test fails when a search entry or registered screen is missing from the menu entries, or when a menu entry is neither registered nor listed as needing no permission of its own.
- [ ] The user-facing overlay's skills and architecture document name the module. The template-maintenance skill names any new marked example region; ticket 01 may edit the same sentence.
- [ ] `pnpm verify --autostart` and the generator's tests pass.
