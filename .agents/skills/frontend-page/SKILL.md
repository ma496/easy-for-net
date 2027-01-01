---
name: frontend-page
description: Add a route to the Next.js app under src/frontend/web/app/[lang] — server page component, _components client component, locale-prefixed routing, the three access layers (proxy.ts sign-in check, auth-urls.ts permissions, tenant-scope routing), i18n keys, nav-items and searchable-items registration. Use for any new screen that is not a full CRUD set.
---

# Adding a page

## Route layout

Every route is locale-prefixed: `app/[lang]/…`. There are no public pages — the dashboard is the
home page (`/`). Route groups:

- `(auth)` — signin, signup, profile, password flows, `select-tenant`, `unauthorized`
- `(app)` — the signed-in app shell (sidebar, header) around the dashboard (`(app)/page.tsx`) and
  every other screen, adding no URL segment (`(app)/settings` is `/settings`); nested route groups
  such as `(app)/(identity)` and `(app)/(tenancy)` group a feature's screens the same way

A screen is a folder with `page.tsx` plus a sibling `_components/` folder holding the interactive
client parts. Dynamic segments are folders, and a screen about one record puts the id first:
`[id]/update/page.tsx`, `[id]/detail/page.tsx` (`/tenants/{id}/detail`). A client
component shared by several screens of one group sits in the group's own `_components/`
(`(app)/(tenancy)/_components/feature-value-editor.tsx`).

**Every screen goes inside `(app)` or `(auth)`, never in a folder directly under `app/[lang]`.** The
only routed folder there is the `[...missing]` catch-all, which calls `notFound()` for a URL that
matches no screen. `App` tells it apart by the root layout's active segment, since every real screen's
segment is a route group (`isUnmatchedRouteSegment` in `lib/utils/unmatched-route.ts`). It renders
that 404 view at once, without waiting for the account info and without running its redirect guards,
so the server reaches the `notFound()`. A screen placed directly under `app/[lang]` would be taken for
the catch-all and skip both. `lib/utils/unmatched-route.test.ts` fails if one appears.

**No loading boundary above a page.** Put no `loading.tsx` on `[lang]` and no `<Suspense>` in the root
layout or `ProviderComponent`. A screen's loading state goes in its route group's own `loading.tsx`
(`(app)/loading.tsx` renders `<AppLoading fill="content" />`, sized to the shell's content column).
`notFound()` answers 404 only if nothing above the page has started the response. Once a boundary
above it has started the stream, the 404 view ships as a 200 with `noindex`, a soft 404.
`app/[lang]/[...missing]/missing-page.test.ts` checks both.

**A page that throws is already handled.** `(app)/error.tsx` shows the failure inside the shell,
`[lang]/error.tsx` everywhere else and `app/global-error.tsx` when the root layout fails. A new shell gets
its own `error.tsx` rendering `ErrorScreen` (`app/[lang]/_components/error-screen.tsx`). Never render an
error's message, name or stack; only its digest.

## The page component (server)

`page.tsx` is a **server** component. It awaits `params`, resolves the title with
`getServerTranslation`, and renders the client component inside `PageContent`:

```tsx
import { getServerTranslation } from '@/i18n'
import { TenantDetailView } from './_components/tenant-detail-view'
import { PageContent } from '@/components/layouts'

/** Props for the tenant detail page, providing the route lang segment and the id of the tenant being shown. */
interface TenantDetailPageProps {
  params: Promise<{
    lang: string
    id: string
  }>
}

/** Server-rendered tenant detail page that resolves the localized title and renders the detail view. */
const TenantDetail = async ({ params }: TenantDetailPageProps) => {
  const { lang, id } = await params
  const title = (await getServerTranslation(lang, 'page.tenants.detail.title')) || 'Tenant Detail'

  return (
    <PageContent title={title} plain>
      <TenantDetailView tenantId={id} />
    </PageContent>
  )
}

export default TenantDetail
```

A route without a dynamic segment types `params: Promise<{ lang: string }>` and passes nothing down.

`PageContent` is the page frame: a header with `title`, an optional `description` line and
`actions` (end-aligned controls such as a primary "create" button), then the body on one card.
`innerClassName` styles that card — constrain form width with it (`max-w-3xl` for most
create/update forms); list and detail screens leave it full width. `plain` drops the card, for a
page that lays out several cards of its own (a detail or settings screen). Colors follow the
token rules in the `ui-component` skill.

## The client component

`_components/<kebab-name>.tsx`, first line `'use client'`, named export, JSDoc above the component.
Everything interactive lives here: RTK Query hooks, Formik forms, tables, modals. Server pages
never call the API directly.

Common imports:

```tsx
import { useTranslation } from '@/i18n'
import { useLocalizedRouter, useTableUrlState } from '@/hooks'
import { Button, ApiErrorMessages, Loader, LocalizedLink } from '@/components/ui'
import { FormInput, FormCheckbox } from '@/components/ui/form'
import { apiErrorAlert, successToast, isAllowed } from '@/lib/utils'
import { useAppSelector } from '@/store/hooks'
import { useTenantGetQuery } from '@/store/api/tenancy'
import { Allow } from '@/allow'
```

Anything that loads data renders in this order: `isLoading` → `<Loader />`, `error` →
`<ApiErrorMessages error={error} />`, no data → a translated "not found" line, then the content —
each state centred in a `flex items-center justify-center` wrapper (on its own `panel` when the page
is `plain`).

**Navigation must stay locale-aware** — use `useLocalizedRouter()` instead of `next/navigation`'s
router, and `<LocalizedLink href="/users">` instead of `next/link`. Pass unprefixed
paths; the helpers add the locale segment (`router.localize(href)` gives the prefixed path for a
full page load).

## Access: sign-in, permissions, tenant scope

Three layers decide whether a screen opens; register the route with each that applies. The last two are
read by one module, `lib/utils/screen-access.ts`: `screenRedirect(authState, path)` says where an account
goes instead of the screen, or `null` to stay, and `canOpenScreen(authState, path)` whether it may open.
`App.tsx` (the client root guard) follows the first; the sidebar, global search and breadcrumbs offer only
what the second allows. Call these; never combine the registry and the scope rules yourself.

1. **`proxy.ts`** (Next 16's renamed middleware) negotiates the locale and checks only that a
   session cookie exists: every page but the anonymous screens `anonymousUrls` in `auth-urls.ts`
   names redirects to `/signin?redirect=…` without one, so a new screen is guarded with no
   registration at all. A new screen that must open signed out joins `anonymousUrls`. It does not check permissions.
2. **`auth-urls.ts`** names the permissions a route needs. A caller lacking them is sent to
   `/unauthorized`.

   ```ts
   { url: '/tenants/{id}/detail', permissions: [Allow.Tenant_Detail] },
   ```

   `{id}` in a url acts as a wildcard segment. Two entries must not match the same pathname — the
   matcher throws (`auth-urls.test.ts` pins this). A screen that depends on the tenant's plan needs
   nothing extra here: the API gates its permission with `RequireFeatures`, so the permission is
   simply absent from a session whose plan withholds it — see `permissions` and `feature-management`.
3. **Tenant scope** — `lib/utils/tenant-routing.ts` declares which scope a path belongs to. It is
   weighed before the permissions: an ordinary account with no usable tenant goes to `/select-tenant`,
   and an account in the wrong scope to the dashboard (`/`), not to `/unauthorized`. Every screen but
   account self-service, the tenant picker and the anonymous screens is **tenant-only by default**:
   a platform account acting in no tenant cannot open it. Add the path prefix to `platformAccessiblePathPrefixes` if the
   screen also answers in platform scope, or to `platformOnlyPathPrefixes` if it belongs to the
   platform alone (a caller acting inside a tenant is then kept out) — or to
   `platformOnlyPathPatterns` for a platform-only screen about one record, whose id comes before
   the screen so no prefix can name it (`/tenants/{id}/features`). See the `multi-tenancy` skill.

`screen-declarations.test.ts` holds these files to one another. It fails when a registered screen or a
search entry is missing from `nav-items.ts`, when a menu entry is neither registered nor on its list of
screens needing no permission, and when a screen's scope contradicts its permission's. Add the scope of a
permission new to `auth-urls.ts` to its `permissionScopes`.

In-page, gate actions with `isAllowed(authState, [Allow.X])` — see the `permissions` skill. Reach for
`useFeature(FeatureNames.X)` (`@/hooks`, `@/feature-names`) only where there is no permission to gate
on, such as a numeric limit or an upsell panel.

## Translations

Add every string to the API's `Features/Localization/Core/Resources/en.json` and to every other
`<code>.json` beside it (the backend's `LocalizationResourceStoreTests` fail when their key sets
differ). Follow
the existing namespaces: `page.<area>.*` (or `page.<area>.<screen>.*`), `form.label.*`,
`form.placeholder.*`, `validation.*`, `table.*`, `navigation.*`, `search.*`, `error.server.*`,
`common.*`.

Server components use `(await getServerTranslation(lang, key)) || 'English'`; client components use
`const { t } = useTranslation()` and `t('key', { min: 3 }) || 'English'` (placeholders are `${min}` in the JSON;
the default after `||` is the key's `en.json` value, which renders when the key is not served).
Both come from `@/i18n`, never a subpath. The `localization` skill covers the third (non-component)
translator, overrides and adding a language.

## Register the destination

- `nav-items.ts` — sidebar entry. Items are either a `NavItem` or a `NavItemGroup` (`{ title, items }`).
  `title` is an i18n key, `url` is unprefixed, `icon` comes from `lucide-react`, and detail routes are
  listed as children with `show: false` so they highlight the parent (and feed the breadcrumbs)
  without appearing in the menu. A CRUD set is one link to its list: the parent's `url` is the list
  page and the create route is a `show: false` child like update — no List/Create submenu, since
  create is reached from the list's toolbar. There is no permission field: the sidebar drops an item whose `url`
  `canOpenScreen` refuses, and a
  parent whose children are all dropped.
- `searchable-items.ts` — global search entry (`{ title: 'search.users', url: '/users' }`),
  filtered the same way. Routes with an `{id}` segment are not listed.

## Checklist

- [ ] `app/[lang]/<group>/<route>/page.tsx` (server, default export)
- [ ] `_components/<name>.tsx` (`'use client'`, named export)
- [ ] `auth-urls.ts` entry if the route needs a permission
- [ ] Scope registered in `lib/utils/tenant-routing.ts` if the screen is not tenant-only
- [ ] `screen-declarations.test.ts` passes, with a new permission's scope or a permission-free screen listed in it
- [ ] Keys in every backend resource file (`Features/Localization/Core/Resources/*.json`)
- [ ] `nav-items.ts` + `searchable-items.ts`
- [ ] `pnpm lint`, `pnpm exec tsc --noEmit`, `pnpm test` and `pnpm build` pass
