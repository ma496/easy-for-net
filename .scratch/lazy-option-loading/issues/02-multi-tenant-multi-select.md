# 02: Multi-tenant: the multi-select uses the same loader

**What to build:** In the multi-tenant web app, a person choosing roles, on the user forms or for a tenant's member, gets the same reliable scrolling, searching, errors and Retry as in the single select. The member modals say only which tenant the roles belong to. See the [spec](../spec.md).

**Blocked by:** 01 (Multi-tenant: the single select loads reliably).

**Status:** ready-for-agent

- [x] The multi-select loads through the option loader, the hook and the shared panel of ticket 01, and its own copy of the loading logic is gone
- [x] Scrolling, searching, errors and Retry behave in the multi-select as ticket 01 describes
- [x] Every preselected value that exists is shown by name, looked up in batches of at most 100 IDs, with a loader test for more than 100
- [x] IDs that are not found are asked for once and get no chip, a failed lookup can be retried, and the form value never changes
- [x] The member add and member roles modals pass only the tenant ID as `filters`, and offer only that tenant's roles
- [x] When the tenant changes, the options start over and the preselected IDs still missing are looked up again, with a loader test
- [x] `generateRequest` is gone from this template, with no compatibility path and no `any` cast on a request
- [x] The chips, the checkbox mark, clearing and validation are unchanged, and the panel still closes after a pick when the unsearched, fully loaded list has one option
- [x] The shared `ui-component` and `frontend-crud` skills have a short note on `filters`
- [x] The user create and update forms and both member modals were checked in the browser: scroll, search, a failed load with Retry, preselected roles, dark mode, right-to-left and a narrow screen
- [x] `pnpm verify --autostart` passes

**Branch:** the one ticket 01 started.
