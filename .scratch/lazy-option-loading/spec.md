# Option loading for the lazy selects

Status: ready-for-agent

## Problem Statement

Two form fields let a person pick from a list the API serves in pages: a single select and a multi-select. Both go wrong in ordinary use, in both templates:

1. After scrolling to the end of the list and then searching, only the first page of matches can be reached.
2. Adding a trailing space to a search empties the list and shows "No options". The same happens on returning to an earlier search after one that failed.
3. A failed load shows "No options", as if there were nothing to pick, and offers no way to try again.
4. The single select marks the chosen row with the word "Selected", in English in every language and on the wrong side in right-to-left ones.
5. When a later page fails to load, the next scroll skips it. Its options are missing with no sign of it.
6. A preselected value that no longer exists is asked for again every time the options change.

For maintainers, each field holds its own copy of the same state machine, spread over effects that interact. Faults 1, 2, 5 and 6 come from that, and no test covers it. A caller that needs one extra filter has to rebuild the paging and the search itself.

Faults 1, 2, 3, 5 and 6 were reproduced against both current fields, with a real RTK Query store and a DOM. Fault 4 was confirmed by reading.

## Solution

Picking from a long list works however the person scrolls and searches. A failed load says why, keeps what was already loaded, and offers Retry. The chosen row is highlighted, as in the other selects.

Option loading moves into one module, the option loader, which both fields use through a thin hook and one shared panel. A caller passes only its extra filters.

## User Stories

1. As a person filling in a form, I want to scroll through every page of a list, so that I can pick any option in it.
2. As a person filling in a form, I want to search after scrolling to the end and still scroll through every match, so that no match is out of reach.
3. As a person filling in a form, I want a trailing space in my search to change nothing, so that the list does not vanish while I type.
4. As a person filling in a form, I want to return to an earlier search and see its matches, so that a detour does not empty the list.
5. As a person typing quickly, I want to see only the matches of my latest search, so that a slow earlier answer does not replace them.
6. As a person filling in a form, I want "No options" only when there are none, so that I can trust it.
7. As a person filling in a form, I want a failed load to say why in my language, so that I know what happened.
8. As a person filling in a form, I want a Retry button after a failed load, so that I can go on without reloading the form.
9. As a person filling in a form, I want the options already loaded to stay when a later page fails, so that I can still pick one.
10. As a person filling in a form, I want Retry to load the page that failed, so that no options are skipped.
11. As a person filling in a form, I want to see when options are loading, so that I know to wait.
12. As a person editing a record, I want its current values shown by name even when they are not on the first page, so that I know what is set.
13. As a person editing a record with very many values, I want all their names loaded, so that none is missing.
14. As a person editing a record, I want a failed name lookup reported with a Retry, so that a set value does not look empty for no reason.
15. As a person editing a record, I want my values left unchanged when their names cannot be loaded, so that saving does not lose data.
16. As a person who picked an option, I want its name to stay shown after I search for something else, so that I can see my choice.
17. As a person using the single select, I want the chosen row highlighted without an English word, so that it reads right in my language.
18. As a person using a right-to-left language, I want the panel and its error state laid out for it, so that it reads naturally.
19. As a person using dark mode or a narrow screen, I want the error state to be readable, so that I can act on it.
20. As a platform administrator adding a member to a tenant, I want to find any account by scrolling or searching, so that I can add the right one.
21. As a platform administrator choosing a member's roles, I want only that tenant's roles offered, so that I cannot pick one from elsewhere.
22. As a platform administrator, I want the options to start over when the tenant they belong to changes, so that two tenants' roles never mix.
23. As an administrator creating or updating a user, I want the roles field to keep working as it does now, so that my routine does not change.
24. As an administrator creating or updating a tenant, I want the edition field to keep working as it does now, so that my routine does not change.
25. As a developer, I want to pass only my extra filters to a lazy select, so that I do not rebuild its paging and search.
26. As a developer, I want the compiler to refuse a filter the field owns, so that I cannot break its paging by accident.
27. As a developer, I want to pass filters inline without causing requests on every render, so that I need not memoize them.
28. As a maintainer, I want one place that loads options, so that a fix reaches both fields.
29. As a maintainer, I want loading tested without a browser, so that these faults do not return.
30. As a developer starting from either template, I want the same behaviour, so that what I learn in one holds in the other.

## Implementation Decisions

**Option loader**

- A plain module outside React. It takes a function that fetches one request, and how to read an item's label, value and disabled state. It offers search, load more, retry and a change of filters or preselected IDs, and publishes its state to subscribers.
- Its state holds the visible options, whether more exist, whether the first or a later page is loading, the error if any, and the known labels.
- It handles each answer as the result of the request that asked for it. An answer to a superseded search or filter is ignored. It never infers a new answer from a changed data reference.
- It owns page, page size, search and the included IDs of every request.
- **Search**: trimmed here. Trimmed text that has not changed does nothing: no clearing, no request. Changed text clears the options and starts from the first page.
- **Load more**: does nothing while a page is loading, after the end, or while an error is shown. Options already present are not added twice.
- **End of list**: reached when the pages loaded cover the `total` the API returns, or when a page comes back empty. A short page alone no longer decides it.
- **Errors**: a failed page does not count as loaded. Retry asks for that same page again.
- **Filters**: compared by content. A change starts from the first page, keeps the search text, and looks up preselected IDs still missing. It never changes the form value.
- **Preselected labels**: each missing ID is asked for once, in batches of at most 100, the API's limit. An ID the API does not return is not asked for again for the same filters. A failed lookup shows the same error state, and Retry repeats it. A lookup carries the caller's filters.
- The labels of options the person picks are kept, so a choice stays named after a new search.
- A doc comment explains why it lives outside React.

**Hook and panel**

- A thin hook connects the loader to the RTK Query lazy hook the caller passes, and keeps the 500 ms search debounce. The first page still loads when the field mounts.
- The two lazy fields share one dropdown panel: search box, option list, loading, empty and error rows. The option list with its rows is a component of its own, outside the portal, so it can be rendered in a test.
- A first-page error replaces the options. A later-page error appears below them. Both show the API's translated message and a button with the existing shared "Retry" text. Scrolling does not retry.
- The single select loses the "Selected" label and keeps the highlighted row. The multi-select keeps its checkbox mark.

**Fields and callers**

- Each field keeps its trigger, value shape, selection, clearing and validation. This includes the multi-select closing after a pick when its unsearched, fully loaded list has one option.
- `filters` replaces `generateRequest`, which is deleted with no compatibility path. Its type is the endpoint's request without the fields the loader owns. The `any` casts on requests go.
- The tenant member add and roles modals pass the tenant ID as their filter. Other callers need no change.
- A value whose label was not found looks as it does now: the placeholder in the single select, no chip in the multi-select.

**Both templates**

- The same change is made in the multi-tenant and the user-facing web app. The user-facing one has no caller that passes filters, and none that uses the single select, but it ships both fields.
- The `ui-component` and `frontend-crud` skills gain a short note on `filters`, in the shared copies and in the user-facing overlay.
- No change to the API, the database, the translations or the dependencies.

**Accepted cost**

- An open list no longer refreshes itself when its cached data is invalidated. It loads afresh on a new search, a change of filters or the next mount.

## Testing Decisions

- A good test acts through a module's interface and checks what it publishes or renders. It does not check internal state, effects or how often something renders. Requests sent count as behaviour here, since faults 1, 2 and 6 are about them.
- **Option loader, the main seam.** Tests pass a fake fetch whose answers they control, call the loader, and check its state and the requests it sent. Cover:
  - each of faults 1, 2, 5 and 6, and the error state behind fault 3, as regression tests;
  - returning to an earlier search after a failed one;
  - answers arriving out of order;
  - a list whose size is an exact multiple of the page size, and an empty page before `total` is reached;
  - filters that are equal in content, and filters that change;
  - preselected IDs that are found, missing, failed and then retried, and more than 100;
  - a picked option keeping its label after a new search.
- **Option list, the smaller seam.** Rendered to static markup in its loading, empty, first-page error and later-page error states, and with a selected row that carries no "Selected" text.
- **Existing select tests** stay as they are for the triggers and clear buttons, adjusted only where their stub needs it.
- Prior art: the existing select tests and the `useListScreen` tests render once to static markup. Effects never run that way, which is why loading is tested at the loader and not through the hook.
- No jsdom or testing-library is added. The hook has no automated test, so it is checked in the browser: scroll, search, a failed load with Retry, and preselected values, in both templates, with dark mode, right-to-left and a narrow screen.
- Tests ship to generated projects, so they must hold in a default one.
- Done means `pnpm verify --autostart` passes and the browser check was made.

## Out of Scope

- The selects that take their options as a prop.
- Loading the first page when the panel opens instead of on mount.
- RTK Query infinite queries, or any change to the list endpoints.
- Keyboard navigation and ARIA roles of the option lists.
- A Retry button on the list screens' error state.
- Showing a value whose label was not found in any new way.

## Further Notes

- The field a fault hurts most is the user picker in the add-member modal: it searches every account, so it can easily run past one page.
- No ADR: the choice is easy to reverse. No glossary term: "option loader" belongs to the implementation, not the domain.
