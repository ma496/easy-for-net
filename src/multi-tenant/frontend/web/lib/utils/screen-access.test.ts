import { describe, expect, it } from 'vitest'
import { Allow } from '@/allow'
import { TenantStatus } from '@/store/api/tenancy/enums'
import type { GetUserInfoResponse, GetUserInfoTenant } from '@/store/api/identity'
import type { AuthState } from './authentication-and-authorization'
import { canOpenScreen, screenRedirect } from './screen-access'

const tenant = (id: string): GetUserInfoTenant => ({ id, name: `Tenant ${id}`, identifier: `t-${id}`, status: TenantStatus.Active, url: `http://t-${id}.example.com` })

/** The auth state of a signed-in account that holds the given permissions. */
const signedIn = (permissions: string[], overrides: Partial<GetUserInfoResponse> = {}): AuthState => {
  const user: GetUserInfoResponse = {
    id: 'user-1',
    username: 'someone',
    email: 'someone@example.com',
    isPlatform: false,
    platformUrl: 'http://app.example.com',
    tenants: [],
    roles: [{ id: 'role-1', name: 'Role', permissions: permissions.map((name) => ({ id: name, name, displayName: name })) }],
    ...overrides,
  }
  return { user, isAuthenticated: true, activeTenant: user.activeTenant, tenants: user.tenants }
}

/** What a session may carry in either acting scope, and what it carries on the platform alone. */
const bothScoped = [
  Allow.User_View,
  Allow.User_Create,
  Allow.User_Update,
  Allow.Role_View,
  Allow.Role_ChangePermissions,
  Allow.Tenant_Detail,
  Allow.TenantMember_View,
  Allow.Localization_View,
  Allow.Settings_View,
  Allow.AuditLog_View,
]
const platformScoped = [Allow.Tenant_View, Allow.Tenant_Create, Allow.Tenant_Update, Allow.Edition_View, Allow.Edition_Update, Allow.FeatureValue_View]

const insideTenant = { tenants: [tenant('a')], activeTenantId: 'a', activeTenant: tenant('a') }

/** The five kinds of signed-in account, each holding every permission its session could carry. */
const administrators = {
  platform: signedIn([...bothScoped, ...platformScoped], { isPlatform: true, tenants: [tenant('a')] }),
  platformInside: signedIn(bothScoped, { ...insideTenant, isPlatform: true }),
  member: signedIn(bothScoped, insideTenant),
  noTenant: signedIn([], { tenants: [tenant('b')] }),
  lostTenant: signedIn(bothScoped, { ...insideTenant, tenants: [tenant('b')] }),
}

/** The same five, holding no permission at all. */
const withoutPermissions = {
  platform: signedIn([], { isPlatform: true }),
  platformInside: signedIn([], { ...insideTenant, isPlatform: true }),
  member: signedIn([], insideTenant),
  noTenant: signedIn([]),
  lostTenant: signedIn([], { ...insideTenant, tenants: [] }),
}

const signedOut: AuthState = { user: undefined, isAuthenticated: false, activeTenant: undefined, tenants: [] }

const STAY = null
const HOME = '/'
const PICKER = '/select-tenant'
const REFUSED = '/unauthorized'

type Destination = string | null
type Row = [path: string, platform: Destination, platformInside: Destination, member: Destination, noTenant: Destination, lostTenant: Destination]

/** Where each administrator goes from each screen. */
const administratorRows: Row[] = [
  ['/', STAY, STAY, STAY, PICKER, PICKER],
  ['/users', STAY, STAY, STAY, PICKER, PICKER],
  ['/users?page=2', STAY, STAY, STAY, PICKER, PICKER],
  ['/users/create', STAY, STAY, STAY, PICKER, PICKER],
  ['/users/{id}/update', STAY, STAY, STAY, PICKER, PICKER],
  ['/roles', STAY, STAY, STAY, PICKER, PICKER],
  ['/roles/{id}/change-permissions', STAY, STAY, STAY, PICKER, PICKER],
  ['/localization', STAY, STAY, STAY, PICKER, PICKER],
  ['/settings', STAY, STAY, STAY, PICKER, PICKER],
  ['/audit-log', STAY, STAY, STAY, PICKER, PICKER],
  ['/notifications', STAY, STAY, STAY, PICKER, PICKER],
  ['/notifications/{id}', STAY, STAY, STAY, PICKER, PICKER],
  // Reading one tenant and its members works in either acting scope.
  ['/tenants/{id}/detail', STAY, STAY, STAY, PICKER, PICKER],
  ['/tenants/a/detail', STAY, STAY, STAY, PICKER, PICKER],
  ['/tenants/{id}/members', STAY, STAY, STAY, PICKER, PICKER],
  // The platform's own screens.
  ['/tenants', STAY, HOME, HOME, PICKER, PICKER],
  ['/tenants/create', STAY, HOME, HOME, PICKER, PICKER],
  ['/tenants/{id}/update', STAY, HOME, HOME, PICKER, PICKER],
  ['/tenants/a/update', STAY, HOME, HOME, PICKER, PICKER],
  ['/tenants/{id}/features', STAY, HOME, HOME, PICKER, PICKER],
  ['/editions', STAY, HOME, HOME, PICKER, PICKER],
  ['/editions/{id}/update', STAY, HOME, HOME, PICKER, PICKER],
  // A screen declared nowhere needs a tenant.
  ['/some-new-feature', HOME, STAY, STAY, PICKER, PICKER],
  // Account self-service and the anonymous screens.
  ['/profile', STAY, STAY, STAY, STAY, STAY],
  ['/change-password', STAY, STAY, STAY, STAY, STAY],
  ['/select-tenant', STAY, STAY, STAY, STAY, STAY],
  ['/signin', STAY, STAY, STAY, STAY, STAY],
  ['/unauthorized', STAY, STAY, STAY, STAY, STAY],
]

/** Where the same accounts go without permissions, so that two reasons apply at once on most rows: the earlier one wins. */
const withoutPermissionRows: Row[] = [
  ['/', STAY, STAY, STAY, PICKER, PICKER],
  ['/users', REFUSED, REFUSED, REFUSED, PICKER, PICKER],
  ['/users/{id}/update', REFUSED, REFUSED, REFUSED, PICKER, PICKER],
  ['/settings', REFUSED, REFUSED, REFUSED, PICKER, PICKER],
  ['/tenants/{id}/detail', REFUSED, REFUSED, REFUSED, PICKER, PICKER],
  ['/tenants/a/members', REFUSED, REFUSED, REFUSED, PICKER, PICKER],
  ['/tenants', REFUSED, HOME, HOME, PICKER, PICKER],
  ['/tenants/{id}/update', REFUSED, HOME, HOME, PICKER, PICKER],
  ['/tenants/a/features', REFUSED, HOME, HOME, PICKER, PICKER],
  ['/editions/create', REFUSED, HOME, HOME, PICKER, PICKER],
  ['/some-new-feature', HOME, STAY, STAY, PICKER, PICKER],
  ['/profile', STAY, STAY, STAY, STAY, STAY],
]

/** Each account's answer for a path, in the order of a row's columns. */
const destinations = (accounts: typeof administrators, path: string) =>
  [accounts.platform, accounts.platformInside, accounts.member, accounts.noTenant, accounts.lostTenant].map((state) => screenRedirect(state, path))

const openings = (accounts: typeof administrators, path: string) =>
  [accounts.platform, accounts.platformInside, accounts.member, accounts.noTenant, accounts.lostTenant].map((state) => canOpenScreen(state, path))

describe('screenRedirect', () => {
  it.each(administratorRows)('sends each kind of administrator from %s to the right place', (path, ...expected) => {
    expect(destinations(administrators, path)).toEqual(expected)
  })

  it.each(withoutPermissionRows)('gives an account without permissions the first reason that applies on %s', (path, ...expected) => {
    expect(destinations(withoutPermissions, path)).toEqual(expected)
  })

  it.each(administratorRows)('leaves %s to the proxy while nobody is signed in', (path) => {
    expect(screenRedirect(signedOut, path)).toBeNull()
  })
})

describe('canOpenScreen', () => {
  it.each(administratorRows)('offers %s only to the administrators it would not send elsewhere', (path, ...expected) => {
    expect(openings(administrators, path)).toEqual(expected.map((destination) => destination === STAY))
  })

  it.each(withoutPermissionRows)('offers %s only to the accounts without permissions it would not send elsewhere', (path, ...expected) => {
    expect(openings(withoutPermissions, path)).toEqual(expected.map((destination) => destination === STAY))
  })

  it.each(administratorRows)('refuses %s while nobody is signed in', (path) => {
    expect(canOpenScreen(signedOut, path)).toBe(false)
  })
})
