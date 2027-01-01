# 03: User-facing: both fields get the same behaviour

**What to build:** In the user-facing web app, a person choosing a user's roles gets the same reliable scrolling, searching, errors and Retry as in the multi-tenant one. The single select, which no screen here uses yet, ships with the same behaviour. See the [spec](../spec.md).

**Blocked by:** 02 (Multi-tenant: the multi-select uses the same loader).

**Status:** ready-for-agent

- [ ] The option loader, the hook, the shared panel and both fields behave as in the multi-tenant web app after ticket 02, with their tests. The templates share no code, so they are copied, not imported
- [ ] The old loading logic, `generateRequest` and the "Selected" text are gone from this template
- [ ] The tests hold in a default generated project: they name no template path and assume no language but English
- [ ] The user-facing overlay's `ui-component` and `frontend-crud` skills have the same note on `filters` as the shared ones
- [ ] The user create and update forms were checked in the browser: scroll, search, a failed load with Retry, preselected roles, dark mode, right-to-left and a narrow screen
- [ ] The single select had the same check on a temporary screen that is not committed
- [ ] `pnpm verify --autostart` passes

**Branch:** the one ticket 01 started. Once this ticket is done, the branch is ready for the user to review and merge.
