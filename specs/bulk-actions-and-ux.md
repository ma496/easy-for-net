Act on many users or notifications at once, recover from page errors, and use every control from the keyboard
Status: done

Every list acts on one row at a time, a page that throws shows Next.js's bare error screen, and some
controls cannot be reached without a mouse. This adds row selection with bulk actions to the users and
notifications lists, error screens a person can recover from, and the missing keyboard access, in both
templates. It is phase 6 of `docs/plans/hardening-and-platform-plan.md` without two-factor sign-in.

## Scope

**Bulk endpoints (both templates)**
- `POST /users/bulk-delete` takes `ids` and needs `User_Delete`.
- `POST /users/bulk-set-active` takes `ids` and `isActive` and needs `User_Update`.
- `POST /notifications/bulk-mark-as-read`, `/bulk-mark-as-unread` and `/bulk-delete` take `ids`, and like
  the single-row ones need only a signed-in caller. No new permission is added.
- The validator refuses an empty list, an empty id and more than 100 ids. Repeated ids count once.
- Every row that may be changed is changed, and the rest are skipped with a reason. The answer is 200 with
  the number of rows that succeeded and a `skipped` list of `{ id, code }`, where `code` is an
  `ErrorCodes` name and never an English message. A row already in the requested state succeeds.
- The rows that may be changed are saved together: an unexpected failure leaves none of them changed.
- An id the caller may not see is skipped with exactly the code an id that does not exist gets.

**Rules for each row**
- Users keep every rule of `UserDeleteEndpoint` and `UserUpdateEndpoint`: read through
  `IUserService.TenantUsers()` (`Users()` in the user-facing template), system-created accounts are
  skipped, and in the multi-tenant template so is an account that reaches beyond the tenant
  (`UserSharedAcrossTenants`). The single and bulk endpoints share one implementation of these rules.
- The caller's own account is skipped with a new error code, so "select all" cannot lock someone out.
- Deleting or deactivating an account ends all its sessions after the change commits, and deactivating
  gives it a new `SecurityStamp`. Activating ends none, and skipped accounts keep theirs. An
  account already inactive loses any session it still has, so a deactivation can be repeated after the
  session store was unreachable.
- Marking read or unread covers every notification `VisibleTo` allows: a personal one through its own
  flag, a tenant-wide or platform-wide one through the caller's visit row only.
- Deleting covers only the caller's personal notifications. A tenant-wide or platform-wide one is
  skipped, since the row belongs to everyone who can see it.
- Each notification request publishes the caller's unread count once, not once per row.

**Selection in the shared table (`components/ui/data-table`)**
- Rows are selected by record id, not by position, and a table can say which rows are selectable.
- A checkbox column with a select-all header, using the existing `DataTableCheckboxCell` and
  `DataTableCheckboxHeader`. Both get accessible names.
- A selection covers the current page only. It clears when the page, page size, sort, search or a filter
  changes and after a bulk action, and a row that leaves the list leaves the selection.
- A bulk bar appears while anything is selected: the count, the table's actions and a clear button. The
  count is announced to screen readers. The card layout on small screens has the same checkboxes, bar
  and a way to select all.
- Tables that do not turn selection on look and behave as they do now.

**Users and notifications screens**
- Users: Delete, Activate and Deactivate, each shown only to callers holding its permission. With neither
  permission there are no checkboxes. System-created accounts and the caller's own are not selectable.
- Notifications: Mark as read, Mark as unread and Delete.
- Delete and Deactivate ask for confirmation, naming how many rows are affected.
- The result says how many rows changed. If any were skipped, it also says how many and why, grouped by
  reason in the user's language.
- The lists, the seat count and the unread badge refresh afterwards.

**Error screens (both templates)**
- `app/[lang]/error.tsx` in the look of `StatusScreen`: "Try again" and a way home, and the error's digest
  for support. It never shows the error's message or stack.
- An `error.tsx` inside each signed-in shell, `(app)` in multi-tenant and `admin` in user-facing, so the
  sidebar and header stay. The user-facing `(site)` and `(account)` groups get one inside their own frame.
- `app/global-error.tsx` for a failure in the root layout. It stands alone with fixed English text,
  because the dictionary and providers may be what failed. It follows the light or dark preference of
  the system and works under the Content Security Policy.
- A user-facing `(account)/loading.tsx`, as the multi-tenant `(auth)` group has.

**Keyboard and screen readers (both templates)**
- The clear buttons in `select.tsx`, `form-select.tsx`, `multi-select.tsx`, `form-multi-select.tsx`,
  `form-lazy-select.tsx` and `form-lazy-multi-select.tsx`, and the remove buttons on the chips of the
  three multi-selects, become real buttons: reachable with Tab, with an accessible name and a visible
  focus ring. They sit beside the trigger button, not inside it. After clearing, focus returns to the
  trigger.
- `treeview.tsx`: a label is a button when the tree has `onNodeClick` and plain text otherwise. The
  expand button has a name and `aria-expanded`, and each checkbox is named after its node.
- Multi-tenant gets the user-facing template's skip link as the first focusable element of the `(app)`
  shell, pointing at its `<main>`. In both templates it shows above the sidebar, on a scrolled page too.

**Guides**
- The `frontend-crud`, `backend-endpoint` and `ui-component` skills describe selection, the bulk bar and
  the shape of a bulk endpoint, so new screens follow the same pattern. Run `pnpm agents:sync`.
- Phase 6 of the plan keeps only two-factor sign-in.

## Out of scope — do not touch

- Two-factor sign-in, which gets its own spec after the audit log.
- Bulk actions on roles, tenants, tenant members, editions, translations and SEO pages.
- Selecting across pages, or everything that matches a filter.
- The routes, responses and rules of the existing single-row endpoints, and "Mark all as read".
- A `loading.tsx` on `[lang]` or on the user-facing `(site)` group: it would start the response before
  `notFound()` and turn a 404 into a 200.
- The show-password buttons, and any wider accessibility audit.
- Sending errors to a monitoring service.

## Done when

- `pnpm verify` passes.
- Integration tests in both templates cover, for each bulk endpoint: success on several rows, a mix of
  allowed and skipped rows with the right codes, 403 without the permission (users), and the validator's
  limits.
- User tests also cover: the caller's own account and a system-created one are skipped; deleted and
  deactivated accounts lose their sessions while skipped ones keep theirs.
- Multi-tenant tests also cover: another tenant's user or notification is skipped with the same code as
  an unknown id and is unchanged; an account shared with another tenant is skipped.
- Notification tests also cover: marking a tenant-wide notification changes only the caller's read state,
  a bulk delete leaves it in place, and one unread count is published per request.
- Vitest covers which rows are selectable, when a selection clears, and how skipped rows are grouped by
  reason.
- By hand, in both templates, in light and dark, at a narrow width and in a right-to-left language:
  - select a full page of users including a protected one, deactivate them, and read the result;
  - mark several notifications read and see the badge drop in a second tab;
  - clear a select, remove a chip, use the tree view and follow the skip link with the keyboard only.
- By hand, on a production build: a page made to throw for the check shows the error screen inside its
  shell and "Try again" recovers; a failure in the root layout shows the global one with no Content
  Security Policy violation; an unknown path still answers 404.
