import { describe, expect, it } from 'vitest'
import { TenantStatus } from '@/store/api/tenancy/enums'
import type { GetUserInfoResponse, GetUserInfoTenant } from '@/store/api/identity'
import {
  isActiveTenantStale,
  isPathAvailable,
  isPlatformAccessiblePath,
  isTenantScopedPath,
  resolvePlatformLanding,
  isWithoutUsableTenant,
} from './tenant-routing'

/** A tenant the caller holds an active membership in, as the account info endpoint reports it. */
const tenant = (id: string): GetUserInfoTenant => ({ id, name: `Tenant ${id}`, identifier: `t-${id}`, status: TenantStatus.Active, url: `http://t-${id}.example.com` })

/** The account info the endpoint answers with, over the part a landing decision is made from. */
const userInfo = (overrides: Partial<GetUserInfoResponse> = {}): GetUserInfoResponse => ({
  id: 'user-1',
  username: 'someone',
  email: 'someone@example.com',
  isPlatform: false,
  platformUrl: 'http://app.example.com',
  tenants: [],
  roles: [],
  ...overrides,
})

describe('isTenantScopedPath', () => {
  it.each([
    '/',
    '/users',
    '/roles/create',
    '/notifications',
    '/tenant-settings',
  ])('treats %s as needing an active tenant', (pathname) => {
    expect(isTenantScopedPath(pathname)).toBe(true)
  })

  it.each([
    '/signin',
    '/signup',
    '/ticket-signin',
    '/profile',
    '/change-password',
    '/unauthorized',
    '/select-tenant',
  ])('treats %s as reachable with no tenant at all', (pathname) => {
    expect(isTenantScopedPath(pathname)).toBe(false)
  })

  it.each(['/tenants', '/tenants/create', '/tenants/abc/members', '/tenants/abc/detail'])(
    'treats the tenancy screen %s as needing an active tenant, since only a platform account opens it without one',
    (pathname) => {
      expect(isTenantScopedPath(pathname)).toBe(true)
    },
  )

  it('does not mistake a tenant-scoped screen for a tenant-free one on a shared prefix', () => {
    expect(isTenantScopedPath('/profile-report')).toBe(true)
  })

  it.each(['/users/', '/users?page=2', '/users#section'])(
    'reads %s as the same screen as its plain form',
    (pathname) => {
      expect(isTenantScopedPath(pathname)).toBe(true)
    },
  )
})

describe('isActiveTenantStale', () => {
  it('is false while there is no selection to discard', () => {
    expect(isActiveTenantStale(undefined)).toBe(false)
    expect(isActiveTenantStale(userInfo({ tenants: [tenant('a'), tenant('b')] }))).toBe(false)
  })

  it('is false while the selection names a tenant the caller may still act in', () => {
    const user = userInfo({
      tenants: [tenant('a'), tenant('b')],
      activeTenantId: 'a',
      activeTenant: tenant('a'),
    })

    expect(isActiveTenantStale(user)).toBe(false)
  })

  it('reads the selection from the active tenant when no id was reported beside it', () => {
    const user = userInfo({ tenants: [tenant('a'), tenant('b')], activeTenant: tenant('a') })

    expect(isActiveTenantStale(user)).toBe(false)
  })

  it('is true when the selection names a membership that ended', () => {
    const user = userInfo({ tenants: [tenant('b')], activeTenantId: 'a', activeTenant: tenant('a') })

    expect(isActiveTenantStale(user)).toBe(true)
  })

  it('is true when the selection names the last membership the caller held', () => {
    const user = userInfo({ tenants: [], activeTenantId: 'a', activeTenant: tenant('a') })

    expect(isActiveTenantStale(user)).toBe(true)
  })

  it('is true when the named selection and the resolved tenant disagree', () => {
    const user = userInfo({
      tenants: [tenant('a'), tenant('b')],
      activeTenantId: 'a',
      activeTenant: tenant('b'),
    })

    expect(isActiveTenantStale(user)).toBe(true)
  })

  it('is false for a platform administrator inside a tenant they are a member of', () => {
    const platformAdmin = userInfo({
      isPlatform: true,
      tenants: [tenant('a')],
      activeTenantId: 'a',
      activeTenant: tenant('a'),
    })

    expect(isActiveTenantStale(platformAdmin)).toBe(false)
  })

  it('is true for a platform administrator whose membership of the selected tenant ended', () => {
    // A platform account enters only the tenants it belongs to, so the tier exempts it from nothing.
    const platformAdmin = userInfo({
      isPlatform: true,
      tenants: [],
      activeTenantId: 'a',
      activeTenant: tenant('a'),
    })

    expect(isActiveTenantStale(platformAdmin)).toBe(true)
  })
})

describe('isPlatformAccessiblePath', () => {
  it.each([
    '/',
    '/users',
    '/roles/abc/update',
    '/notifications',
    // efn:examples:start
    '/ui/buttons',
    // efn:examples:end
    '/tenants',
    '/tenants/abc/detail',
    '/localization',
    '/settings',
    '/audit-log',
  ])('lets a platform administrator with no tenant use %s', (pathname) => {
    expect(isPlatformAccessiblePath(pathname)).toBe(true)
  })

  it.each(['/users-report', '/some-new-feature'])('keeps %s tenant-only', (pathname) => {
    expect(isPlatformAccessiblePath(pathname)).toBe(false)
  })
})

describe('isPathAvailable', () => {
  const platformAdmin = userInfo({ isPlatform: true })

  it('hides tenant-only screens from a platform administrator acting in no tenant', () => {
    expect(isPathAvailable(platformAdmin, '/some-new-feature')).toBe(false)
    expect(isPathAvailable(platformAdmin, '/users')).toBe(true)
    expect(isPathAvailable(platformAdmin, '/profile')).toBe(true)
  })

  it('hides nothing tenant-scoped from anyone acting in a tenant or without the platform tier', () => {
    const acting = userInfo({ isPlatform: true, tenants: [tenant('a')], activeTenant: tenant('a') })

    expect(isPathAvailable(acting, '/some-new-feature')).toBe(true)
    expect(isPathAvailable(userInfo(), '/some-new-feature')).toBe(true)
  })

  it("hides the platform's own screens from a caller acting in a tenant, whatever their tier", () => {
    const platformInside = userInfo({ isPlatform: true, tenants: [tenant('a')], activeTenant: tenant('a') })
    const memberInside = userInfo({ tenants: [tenant('a')], activeTenant: tenant('a') })

    // The permissions these declare are platform-scoped, so a tenant session never carries them:
    // the caller is in the other scope rather than short of a grant.
    expect(isPathAvailable(platformInside, '/tenants')).toBe(false)
    expect(isPathAvailable(platformInside, '/tenants/create')).toBe(false)
    expect(isPathAvailable(memberInside, '/tenants')).toBe(false)
    // A tenant's entitlements are the platform's to edit, even though the id sits before the screen.
    expect(isPathAvailable(platformInside, '/tenants/a/features')).toBe(false)
    expect(isPathAvailable(memberInside, '/tenants/a/features')).toBe(false)
    // So is the tenant itself.
    expect(isPathAvailable(platformInside, '/tenants/a/update')).toBe(false)
    expect(isPathAvailable(memberInside, '/tenants/a/update')).toBe(false)

    // Reading one tenant and administering its members are exercisable in either scope, so they stay
    // open to a caller inside the tenant they are about.
    expect(isPathAvailable(memberInside, '/tenants/a/detail')).toBe(true)
    expect(isPathAvailable(memberInside, '/tenants/a/members')).toBe(true)
  })

  it('opens settings in both scopes: the platform in no tenant, and a tenant from inside it', () => {
    const platformInside = userInfo({ isPlatform: true, tenants: [tenant('a')], activeTenant: tenant('a') })
    const memberInside = userInfo({ tenants: [tenant('a')], activeTenant: tenant('a') })

    expect(isPathAvailable(platformAdmin, '/settings')).toBe(true)
    expect(isPathAvailable(platformInside, '/settings')).toBe(true)
    expect(isPathAvailable(memberInside, '/settings')).toBe(true)
  })

  it("opens the audit log in both scopes: the platform's own in no tenant, and a tenant's from inside it", () => {
    const platformInside = userInfo({ isPlatform: true, tenants: [tenant('a')], activeTenant: tenant('a') })
    const memberInside = userInfo({ tenants: [tenant('a')], activeTenant: tenant('a') })

    expect(isPathAvailable(platformAdmin, '/audit-log')).toBe(true)
    expect(isPathAvailable(platformInside, '/audit-log')).toBe(true)
    expect(isPathAvailable(memberInside, '/audit-log')).toBe(true)
  })

  it("leaves the platform's own screens open to a caller acting in no tenant", () => {
    expect(isPathAvailable(platformAdmin, '/tenants')).toBe(true)
    expect(isPathAvailable(userInfo(), '/tenants')).toBe(true)
    expect(isPathAvailable(platformAdmin, '/tenants/a/features')).toBe(true)
  })
})

describe('resolvePlatformLanding', () => {
  it('sends a platform administrator acting in no tenant to the dashboard', () => {
    expect(resolvePlatformLanding(userInfo({ isPlatform: true }))).toBe('/')
    expect(resolvePlatformLanding(userInfo({ isPlatform: true, tenants: [tenant('a'), tenant('b')] }))).toBe('/')
  })

  it('honours a redirect they can use and ignores one that needs a tenant', () => {
    const user = userInfo({ isPlatform: true })

    expect(resolvePlatformLanding(user, '/users')).toBe('/users')
    expect(resolvePlatformLanding(user, '/some-new-feature')).toBe('/')
  })

  it('leaves everyone else to the tenant landing decision', () => {
    expect(resolvePlatformLanding(undefined)).toBeNull()
    expect(resolvePlatformLanding(userInfo())).toBeNull()
    expect(
      resolvePlatformLanding(userInfo({ isPlatform: true, tenants: [tenant('a')], activeTenant: tenant('a') })),
    ).toBeNull()
  })
})

describe('isWithoutUsableTenant', () => {
  it('leaves a caller the server knows nothing about alone', () => {
    expect(isWithoutUsableTenant(undefined)).toBe(false)
  })

  it('holds for an ordinary caller who belongs to no tenant, so the guard can send them to the tenant picker', () => {
    expect(isWithoutUsableTenant(userInfo({ tenants: [] }))).toBe(true)
  })

  it('holds for an ordinary caller whose session names no tenant, though they have some elsewhere', () => {
    expect(isWithoutUsableTenant(userInfo({ tenants: [tenant('a'), tenant('b')] }))).toBe(true)
  })

  it('holds for an ordinary caller whose selection has gone stale', () => {
    const suspended = userInfo({ tenants: [tenant('b')], activeTenantId: 'a', activeTenant: tenant('a') })
    const revoked = userInfo({ tenants: [], activeTenantId: 'a', activeTenant: tenant('a') })
    const deleted = userInfo({ tenants: [tenant('b')], activeTenant: tenant('a') })

    expect(isWithoutUsableTenant(suspended)).toBe(true)
    expect(isWithoutUsableTenant(deleted)).toBe(true)
    expect(isWithoutUsableTenant(revoked)).toBe(true)
  })

  it('does not hold for a caller acting in the tenant the host gave them', () => {
    const user = userInfo({ tenants: [tenant('a'), tenant('b')], activeTenantId: 'a', activeTenant: tenant('a') })

    expect(isWithoutUsableTenant(user)).toBe(false)
  })

  it('never holds for a platform administrator, with a tenant or without one', () => {
    // Their own authority lives in platform scope, so there is never a tenant they lack.
    const outside = userInfo({ isPlatform: true, tenants: [tenant('a'), tenant('b')] })
    const inside = userInfo({ isPlatform: true, tenants: [tenant('a')], activeTenantId: 'a', activeTenant: tenant('a') })

    expect(isWithoutUsableTenant(outside)).toBe(false)
    expect(isWithoutUsableTenant(inside)).toBe(false)
  })
})
