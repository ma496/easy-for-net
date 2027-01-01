---
name: frontend-crud
description: Build the standard list/create/update/delete admin screens for an entity under src/frontend/web/app/[lang]/admin — data table with URL-synced paging, sorting, search, filter panel and export, icon-only toolbar actions and a per-row actions menu gated by permission and row state, Formik + Yup create/update forms, and revalidating the public pages after a save they show. Use when scaffolding CRUD UI for a new entity.
---

# CRUD screens

CRUD screens are administration, so they live in the admin area (`/admin`, behind `AuthGuard` and
`Admin.Access`). The users feature is the reference implementation (roles and SEO pages follow the
same shape); copy its structure:

```
app/[lang]/admin/(<group>)/<entity>/        (or app/[lang]/admin/<entity>/ with no group)
  page.tsx                                  (the list, at /admin/<entity>)
  _components/<entity>-table.tsx
  _components/<entity>-filter-panel.tsx
  create/page.tsx
  create/_components/<entity>-create-form.tsx
  [id]/update/page.tsx
  [id]/update/_components/<entity>-update-form.tsx
```

A screen about one record puts the id before the screen: `/admin/<entity>/{id}/<action>`
(`/admin/users/{id}/update`), so the id names the record and the last segment the screen. Build
every one of these addresses with `adminPath(...)` from `@/lib/paths` — `adminPath('/users/create')`,
``adminPath(`/users/${id}/update`)`` — never a hand-written `/admin/…`. The filter panel is optional
(roles and SEO pages have none); further row screens such as `[id]/detail` are added the same way
and linked from the row actions.

Page components (server) are covered by the `frontend-page` skill; the API slice by
`rtk-query-api`. This skill covers the client components.

## List table

`'use client'`, driven by `useTableUrlState` (the address), `useListScreen` (request, loading, error, export)
and `DataTableProvider` (TanStack Table under the hood).

```tsx
const url = useTableUrlState({
  filters: {
    isActive: parseAsStringEnum(['true', 'false'] as const).withOptions({ clearOnDefault: true, history: 'push' }),
    roleId: parseAsString.withOptions({ clearOnDefault: true, history: 'push' }),
  },
})
```

`useTableUrlState` keeps `page`, `size`, `search`, `sort`, `dir` and your filters in the query
string (nuqs). `useListScreen` reads the table's part of it, so a screen itself uses only `url.search` (the
applied search), `url.filters.<key>`, `url.filters.setMany({...})` and `url.resetPage()`.

```tsx
const list = useListScreen({
  url,
  useQuery: useUserListQuery,
  useLazyQuery: useLazyUserListQuery,             // only with an export
  args: (request) => ({                           // `(request) => request` without filters
    ...request,
    isActive: getIsActiveValue(appliedFilters.isActive),
    roleId: appliedFilters.roleId || undefined,
  }),
  export: {
    name: 'users',                                // the file's name
    title: t('page.users.title') || 'Users',      // the sheet's name
    row: (user: UserListDto) => ({                // annotate the row: the query hooks do not give its type away
      [t('table.columns.userName') || 'User Name']: user.username,
      [t('table.columns.email') || 'Email']: user.email,
    }),
  },
})

if (list.error) return <ListError error={list.error} />

return (
  <DataTableProvider {...list.table} columns={columns}>
    <DataTableToolbar>
      <DataTableFilterButton {...filters.button} />
      {/* create link */}
      <DataTableExportButton {...list.exportButton} />
    </DataTableToolbar>
    {filters.isOpen && <UserFilterPanel {...filters.panel} />}
    <DataTable />
    <DataTablePagination siblingCount={1} />
  </DataTableProvider>
)
```

- `args` builds the endpoint's own request, for the table and for an "all records" export alike (`request.all` is
  set only for the export). An endpoint with other names maps them there, as the localization texts do. One that
  refuses an unknown sort field drops it there, as notifications do.
- Never build a request from `url.page` or `url.sortField`, call `exportData`, or set `rowCount` in a screen:
  `hooks/list-screens.test.ts` and `components/ui/data-table/list-errors.test.ts` fail on it.
- The provider goes back to the last page there is when the current one came back empty (its last rows were
  deleted). After an error `list.table` leaves the count unknown, since no rows and a zero would look like that
  too. So a screen may keep its toolbar on an error, as the audit log does, and show the error in place of
  `<DataTable>` alone.
- Export headers and the sheet name are translated: use the column's own `table.columns.*` key. Two headers with
  the same text would become one column.
- The API allows only a few exports a minute. The hook shows a refusal and saves no file.
- What only one screen needs stays in that screen. The audit log wraps `list.exportButton.onExport`, which answers
  the list it saved, to warn about a capped export; and it wraps its query hook to pass a query option.

Columns are built with `createDataTableColumnHelper<UserListDto>()` from `@/components/ui/data-table`, wrapped in `columnHelper.columns([...])`; the actions column is
`columnHelper.display({ id: 'actions', header: t('table.actions') || 'Actions', ... })` and renders
`DataTableRowActions` — a three-dot trigger opening a portaled menu of labelled actions, which
renders nothing when every entry is hidden. Gate each entry with `hidden` rather than leaving it out
of the array, give it a translated `label`, and use `href` for navigation (locale-aware) or `onClick`
for a mutation; `variant` is `default | primary | success | warning | danger`:

```tsx
cell: (info) => (
  <DataTableRowActions
    actions={[
      { label: t('common.edit') || 'Edit', icon: <Pencil className="h-4 w-4" />, href: adminPath(`/users/${info.row.original.id}/update`), hidden: !canUpdate },
      { label: t('common.delete') || 'Delete', icon: <Trash2 className="h-4 w-4" />, variant: 'danger', onClick: () => handleDelete(info.row.original.id), disabled: isDeletingUser, hidden: !canDelete },
    ]}
  />
),
```

Headers are translated (`t('table.columns.email') || 'Email'`). Set `enableSorting: false` on computed columns —
and remember any sortable column must also be whitelisted in the backend list validator.

Below `md` the same `<DataTable />` renders each row as a card instead of a table row, with a sort
select standing in for the clickable headers (`cardsBelow="sm" | "lg"` moves the breakpoint, `false`
keeps the table everywhere). The cells keep their renderers and the headers become field labels; the
`actions` column sits top-right and the first data column is the heading. Place the rest with
`meta.card` so a card reads at a glance — `subtitle` for the identifying second line (email,
identifier), `badge` for a status pill at the end of the heading, by the actions menu, `wide` for long text, `hidden` for what a
phone can do without, `title` when the heading is not the first column:

```tsx
columnHelper.accessor('email', { meta: { card: 'subtitle' }, header: t('table.columns.email') || 'Email', cell: (info) => info.getValue() }),
columnHelper.accessor('isActive', { meta: { card: 'badge' }, header: t('table.columns.isActive') || 'Active', cell: ... }),
```

Gating combines the caller's permissions with facts about the row. A row whose DTO extends
`SystemCreatedDto` will be refused on update/delete, so hide those actions up front
(`hidden: !(canDelete && !row.systemCreated)`), and hide any action the row's state rules out (an *activate* only while the row is inactive, a *delete*
only while nothing still references it):

```tsx
const authState = useAppSelector((state) => state.auth)
const canCreate = isAllowed(authState, [Allow.User_Create])
const canUpdate = isAllowed(authState, [Allow.User_Update])
const canDelete = isAllowed(authState, [Allow.User_Delete])
```

Toolbar actions are **icon-only** `DataTableToolbarButton`s — the `label` becomes the tooltip and
the accessible name; pass `href` for navigation or `onClick` for an action, and `primary` on the
screen's main action (create) to fill it with the accent colour. Export is
`DataTableExportButton`, filters `DataTableFilterButton`:

```tsx
{canCreate && <DataTableToolbarButton primary label={t('table.createLink') || 'Create'} icon={<Plus size={16} />} href={adminPath('/users/create')} />}
<DataTableExportButton {...list.exportButton} />
```

When the row's or the server's state rules an action out for now, keep it visible but `disabled` and
let the `label` (its tooltip) say why, rather than hiding it — the visitor then knows the action exists.

A row action runs through `runRowAction`: it asks, sends the request, then shows the error, the `message` of a
`success: false` answer, or the success toast. It answers whether the action was done, for a follow-up such as
`router.refresh()`; leave `confirm` out of an action that needs none:

```tsx
const handleDelete = (id: string) =>
  runRowAction({
    confirm: () => confirmDeleteAlert({ titleText: t('page.users.deleteTitle') || 'Delete User', text: t('page.users.deleteConfirm') || 'Are you sure you want to delete this user?' }),
    run: () => deleteUser({ id }),
    successText: t('page.users.deleteSuccess') || 'User deleted successfully',
  })
```

It is for a single row only; a bulk action reports with `showBulkResult` (below).

When the entity is something the **public site shows** — an SEO page, or anything a `(site)` page
renders through a cached server fetch — call `revalidatePublicCache(['seo'])` (or `['localization']`;
`lib/revalidate-client.ts`) after a successful create, update or delete, before navigating away. It
posts to `/admin/revalidate`, which checks the caller's own permission for the tag
(`lib/revalidate-rule.ts`), and is best effort: a failure only means the old copy lives out its five
minutes. The SEO table and form (`admin/seo/_components/seo-page-table.tsx`, `seo-page-form.tsx`) do
exactly this. A new cache tag needs an entry in `REVALIDATABLE_TAGS` naming the permission that may
clear it — see the `seo` skill.

## Selecting rows and bulk actions

`UserTable` is the reference; the API side is under *Bulk endpoints* in `backend-endpoint`.
`enableRowSelection` on the provider adds the checkbox column (never declare a `select` column
yourself) and `bulkActions` on `<DataTable>` fills the bar that shows while rows are selected:

```tsx
const handleBulkDelete = async (rows: UserListDto[], { clearSelection, focusSelectAll, focusBar }: DataTableBulkActionHelpers) => {
  // confirmDeleteAlert first, naming rows.length
  const { data, error } = await bulkDelete({ ids: rows.map((row) => row.id) })
  if (error) { apiErrorAlert(error, undefined, focusBar); return }   // the selection stays to retry; focus goes to the bar
  clearSelection()                              // before the result, which may open a dialog
  await showBulkResult({ ...data, successText: t('…', { count: data.succeeded }) || `…: ${data.succeeded}`, onClose: focusSelectAll })
}

<DataTableProvider
  enableRowSelection={canUpdate || canDelete}
  getRowId={(row) => row.id}
  getRowLabel={(row) => row.username}
  getSelectBlockedReason={(row) => (row.systemCreated ? t('…') || '…' : undefined)}
  selectionScope={JSON.stringify([url.search, appliedFilters.isActive, appliedFilters.roleId])}
  selectionDisabled={isBulkActionPending}
  …
>
  <DataTable bulkActions={[{ label, icon, variant: 'danger', onClick: handleBulkDelete, isLoading: isBulkDeleting, hidden: !canDelete }]} />
```

- A selection covers the current page. It clears when the page, page size, sort or `selectionScope`
  changes, so put the **applied** search (`url.search`, not `url.searchInput`) and every filter in it.
- `getSelectBlockedReason` returns the translated reason a row cannot be selected. Block only what the
  row's data settles; the API skips the rest, and `showBulkResult` lists why, grouped by code.
- `disabled` may be a function of the selected rows, for an action that would change none of them.
- Confirm a delete or anything that shuts someone out (a deactivation), not a change undone as easily. Texts take the form `Label: ${count}`: there are no plurals.
- The mutation invalidates the collection tag, plus whatever the action changes besides (a count, seats).

## Filter panel

The shared `DataTableFilterButton` goes in the toolbar (icon-only, shows the active-filter count);
the route supplies an `<Entity>FilterPanel` rendered between the toolbar and the table. The panel is
controlled (`filters`, `onChange`, `onSearch`, `onClear`) and edits a **draft** that `useFilterDraft` keeps. The
draft follows the applied filters each time they change while the panel is open. *Search* applies it and closes
the panel; *Clear* resets the filters and leaves it open; both go back to the first page:

```tsx
const appliedFilters: UserFilters = { isActive: url.filters.isActive ?? '', roleId: url.filters.roleId ?? '' }
const filters = useFilterDraft({
  url,
  applied: appliedFilters,
  apply: (draft) =>
    url.filters.setMany({
      isActive: draft.isActive === '' ? null : (draft.isActive as 'true' | 'false'),
      roleId: draft.roleId || null,
    }),
})
```

`null` clears a filter from the URL. Spread `filters.button` on the button and `filters.panel` on the panel, and
render the panel while `filters.isOpen`. Export the panel's `<Entity>Filters` interface, with every field a
string, so the table can type the applied filters. Its fields are the bare `Select` from `@/components/ui/form` (`size="sm"`),
not the Formik-bound ones. Options that come from the API (a role dropdown, for example) are loaded in
the panel as one large page (`useRoleListQuery({ page: 1, pageSize: 100, … })`, never `all`, which counts as an
export), guarded by `<Loader />` and `<ApiErrorMessages />`.

## Create / update forms

Formik + Yup, with the schema built from `t` so messages are localized:

```tsx
const createValidationSchema = (t: (key: string, params?: Record<string, string | number>) => string) =>
  Yup.object().shape({
    username: Yup.string()
      .required(t('validation.required') || 'Field is required')
      .min(3, t('validation.minLength', { min: 3 }) || 'Field must be at least 3 characters'),
    roles: Yup.array().of(Yup.string())
      .required(t('validation.required') || 'Field is required')
      .min(1, t('validation.atLeastOneSelected') || 'At least one item must be selected'),
  })

type FormValues = Yup.InferType<ReturnType<typeof createValidationSchema>>
```

Mirror the backend FluentValidation rules (lengths, required, email) so the user sees the error
before the round trip. Then:

```tsx
<Formik<FormValues> initialValues={{ /* ... */ }} validationSchema={validationSchema} onSubmit={onSubmit}>
  {() => (
    <Form noValidate className="grid grid-cols-1 gap-4 sm:grid-cols-2">
      <FormInput name="username" label={t('form.label.username') || 'Username'} placeholder={t('form.placeholder.username') || 'Enter username'} required autoFocus />
      <FormLazyMultiSelect<RoleListDto, RoleListRequest>
        name="roles"
        label={t('form.label.roles') || 'Roles'}
        useLazyQuery={useLazyRoleListQuery}
        getLabel={(role) => role.name}
        getValue={(role) => role.id}
        pageSize={20}
        required
      />
      <FormCheckbox name="isActive" label={t('form.label.isActive') || 'Active'} />
      <div className="flex justify-end gap-4 sm:col-span-2">
        <Button type="button" variant="outline" onClick={() => router.push(adminPath('/users'))} disabled={isSaving}>
          {t('common.cancel') || 'Cancel'}
        </Button>
        <Button type="submit" isLoading={isSaving}>{t('common.submit') || 'Submit'}</Button>
      </div>
    </Form>
  )}
</Formik>
```

A longer form may group its fields instead: the admin screens wrap them in `FormSection`
(`title`, `description`, `columns={1 | 2}`) and the buttons in `FormActions`, both from the admin
area's own `admin/_components/form-layout.tsx` — promote it to `components/` (see `ui-component`)
once a screen outside the admin area needs it.

Formik-bound fields come from `@/components/ui/form`: `FormInput`, `FormPasswordInput`,
`FormTextarea`, `FormSelect`, `FormMultiSelect`, `FormLazySelect`, `FormLazyMultiSelect`,
`FormCheckbox`, `FormRadio`, `FormDatePicker`. Use them inside Formik — the bare `Input`, `Select`,
`Checkbox`, … are for use outside a form (the filter panel). `FileUpload` / `MultiFileUpload` are not
Formik-bound: they upload on selection and hand back the stored file through `onUploaded`, which the
form then writes with `setFieldValue` — see the `file-storage` skill.

Submit handler:

```tsx
const result = await createUser(payload)
if (result.error) { apiErrorAlert(result.error); return }
successToast.fire({ text: t('page.users.createSuccess') || 'User created successfully' })
router.push(adminPath('/users'))   // useLocalizedRouter, unprefixed path
```

The **update** form additionally loads the row and guards the render order:
`isLoading` → `<Loader />`, `error` → `<ApiErrorMessages error={...} />`, no data →
`t('error.server.userNotFound') || 'User not found'` (each centred, in `FormState` where the form uses `form-layout`),
and only then the form, with `initialValues` taken from the
fetched row. A lazy select there takes `selectedItemIds={userData.roles}` so the already-chosen
options are fetched and labelled. When only some options fit (active users, say), either lazy select takes
the endpoint's extra fields as `filters={{ isActive: true }}`, inline; it sets paging and
search itself. The id travels in the path, so the payload is `{ ...values, id: userId }` and read-only fields shown in the form are stripped before sending.

## Don't forget

- Every label, placeholder, column header, toast and confirm string needs a key in
  every backend resource file (`Features/Localization/Core/Resources/*.json`) — see the
  `localization` skill; error copy is keyed by backend error code,
  see `api-error-handling`.
- A field or widget the shared library does not have yet belongs in `components/ui` — see the
  `ui-component` skill — not in the route's `_components/`.
- Register list/create/update routes in `auth-urls.ts` (through the `admin(...)` helper, which adds
  `Admin.Access`), `nav-items.ts` and `searchable-items.ts` — see `frontend-page`.
- The web gating only hides what the API would refuse; every endpoint behind the screens checks its
  own permission — see `permissions`.
- `pnpm lint`, `pnpm exec tsc --noEmit`, `pnpm test` and `pnpm build` before calling it done.
