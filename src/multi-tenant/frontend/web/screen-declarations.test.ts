import { describe, expect, it } from 'vitest'
import { Allow } from './allow'
import { authUrls } from './auth-urls'
import { navItems, type NavItem } from './nav-items'
import { searchableItems } from './searchable-items'
import { type AuthState, screenRedirect } from './lib/utils'
import { TenantStatus } from './store/api/tenancy/enums'

/**
 * Holds the files that declare screens to one another: the registry of guarded screens
 * (`auth-urls.ts`), the menu entries (`nav-items.ts`), the search entries (`searchable-items.ts`) and
 * the scope rules (`lib/utils/tenant-routing.ts`).
 */

/** The menu entries that need no permission of their own, and so are in no registry entry. */
const unregisteredMenuUrls = [
  '/notifications',
  '/notifications/{id}',
  // efn:examples:start
  '/ui/form-elements',
  '/ui/buttons',
  '/ui/cards',
  '/ui/date-picker',
  '/ui/date-view',
  '/ui/treeview',
  '/ui/file-upload',
  '/ui/tooltips',
  // efn:examples:end
]

type Scope = 'Platform' | 'Tenant' | 'Both'

/** The scope the API declares each permission the registry uses with (the `*PermissionsProvider` classes), copied by hand. */
const permissionScopes: Record<string, Scope> = {
  [Allow.User_View]: 'Both',
  [Allow.User_Create]: 'Both',
  [Allow.User_Update]: 'Both',
  [Allow.Role_View]: 'Both',
  [Allow.Role_Create]: 'Both',
  [Allow.Role_Update]: 'Both',
  [Allow.Role_ChangePermissions]: 'Both',
  [Allow.Tenant_View]: 'Platform',
  [Allow.Tenant_Create]: 'Platform',
  [Allow.Tenant_Update]: 'Platform',
  [Allow.Tenant_Detail]: 'Both',
  [Allow.TenantMember_View]: 'Both',
  [Allow.Edition_View]: 'Platform',
  [Allow.Edition_Create]: 'Platform',
  [Allow.Edition_Update]: 'Platform',
  [Allow.FeatureValue_View]: 'Platform',
  [Allow.Localization_View]: 'Both',
  [Allow.Settings_View]: 'Both',
  [Allow.AuditLog_View]: 'Both',
}

/** Where a screen needing a permission of each scope sends an account that holds it: nowhere, or to the dashboard from the wrong acting scope. */
const destinationsByScope: Record<Scope, { onPlatform: string | null; insideTenant: string | null }> = {
  Platform: { onPlatform: null, insideTenant: '/' },
  Tenant: { onPlatform: '/', insideTenant: null },
  Both: { onPlatform: null, insideTenant: null },
}

const tenant = { id: 'a', name: 'Tenant a', identifier: 'a', status: TenantStatus.Active, url: 'http://a.example.com' }

/** An account holding every permission there is, so that only the scope rules can turn it away. */
const holdingEverything = (activeTenant?: typeof tenant): AuthState => ({
  isAuthenticated: true,
  activeTenant,
  tenants: [tenant],
  user: {
    id: 'user-1',
    username: 'someone',
    email: 'someone@example.com',
    isPlatform: true,
    platformUrl: 'http://app.example.com',
    tenants: [tenant],
    activeTenantId: activeTenant?.id,
    activeTenant,
    roles: [{ id: 'role-1', name: 'Role', permissions: Object.values(Allow).map((name) => ({ id: name, name, displayName: name })) }],
  },
})

const urlsOf = (items: NavItem[]): string[] => items.flatMap((item) => [...(item.url === undefined ? [] : [item.url]), ...urlsOf(item.children ?? [])])

/** Every address among the menu entries, hidden ones included. */
const menuUrls = new Set(urlsOf(navItems.flatMap((entry) => ('items' in entry ? entry.items : [entry]))))
const registeredUrls = new Set(authUrls.map((authUrl) => authUrl.url))

/** Each registered screen once for every permission it needs. */
const guardedScreens = authUrls.flatMap(({ url, permissions }) => (permissions ?? []).map((permission) => ({ url, permission })))

describe('the screen declarations', () => {
  it('names every search entry among the menu entries', () => {
    expect(searchableItems.map((item) => item.url).filter((url) => !menuUrls.has(url))).toEqual([])
  })

  it('names every registered screen among the menu entries', () => {
    expect([...registeredUrls].filter((url) => !menuUrls.has(url))).toEqual([])
  })

  it('registers every menu entry but those listed here as needing no permission', () => {
    expect([...menuUrls].filter((url) => !registeredUrls.has(url)).sort()).toEqual([...unregisteredMenuUrls].sort())
  })

  it.each(guardedScreens)('opens $url in the scope of $permission', ({ url, permission }) => {
    const scope = permissionScopes[permission]
    expect(scope, `${permission} has no scope listed in this test`).toBeDefined()

    expect({
      onPlatform: screenRedirect(holdingEverything(), url),
      insideTenant: screenRedirect(holdingEverything(tenant), url),
    }).toEqual(destinationsByScope[scope])
  })
})
