# 01: Multi-tenant: the single select loads reliably

**What to build:** In the multi-tenant web app, a person picking an edition for a tenant, or an account to add to a tenant, can scroll and search the whole list, sees why a load failed and can retry it, and sees the current value by name. Loading comes from the new option loader, through the thin hook and the shared panel, as the [spec](../spec.md) describes. The multi-select is not moved yet and keeps working as it does now.

**Blocked by:** None (can start immediately).

**Status:** ready-for-agent

- [x] The option loader is a plain module outside React, built test-first against a fake fetch, with a doc comment saying why it lives there
- [x] After scrolling to the end and searching, every page of the matches can be reached
- [x] A trailing space in the search neither clears the list nor sends a request, and returning to an earlier search after a failed one shows its matches
- [x] An answer to a superseded search is ignored
- [x] The list ends when the loaded pages cover `total`, or when a page comes back empty
- [x] A failed first page shows the API's translated message and a Retry button in place of the options; a failed later page shows them below the options already loaded
- [x] Retry asks for the page that failed, scrolling does not retry, and no page is skipped
- [x] A preselected value is shown by name when it is not on the first page. Its ID is asked for once; if not found it is not asked for again, and if the lookup fails the panel shows the error and Retry repeats it. The form value never changes
- [x] A picked option stays named after a new search
- [x] The chosen row is highlighted and carries no "Selected" text
- [x] The single select takes `filters`, typed without the fields the loader owns, in place of `generateRequest`, with no `any` cast on a request
- [x] `filters` is compared by content: an equal object sends no request, and a change starts from the first page and keeps the search text
- [x] The option list is a component outside the portal, tested as static markup when loading, when empty, with each error state and with a selected row
- [x] The trigger, value shape, clearing and validation are unchanged, and the first page still loads on mount
- [x] Both tenant forms and the account picker of the member add modal were checked in the browser: scroll, search, a failed load with Retry, a preselected edition, dark mode, right-to-left and a narrow screen
- [x] `pnpm verify --autostart` passes

**Branch:** tickets 01 to 03 share one branch, merged once after 03, so the fields and the templates do not ship out of step.
