import { describe, expect, it } from 'vitest'
import { Allow } from '@/allow'
import type { AuthState } from './authentication-and-authorization'
import { canOpenScreen, decideGuardRedirect } from './screen-access'

const decide = (path: string, granted: string[] | null, isSettled = true) =>
  decideGuardRedirect({
    path,
    isSettled,
    isAuthenticated: granted !== null,
    isPermitted: (permissions) => permissions.every((permission) => (granted ?? []).includes(permission)),
  })

describe('decideGuardRedirect', () => {
  it('decides nothing until the account info has answered', () => {
    expect(decide('/admin/users', null, false)).toBeNull()
  })

  it('sends a visitor without a session to sign in, returning to the screen afterwards', () => {
    expect(decide('/admin/users', null)).toBe('/signin?redirect=%2Fadmin%2Fusers')
    expect(decide('/account/profile', null)).toBe('/signin?redirect=%2Faccount%2Fprofile')
  })

  it('lets a signed-in visitor open their own account screens', () => {
    expect(decide('/account/profile', [])).toBeNull()
  })

  it('keeps an account without Admin.Access out of the whole admin area', () => {
    expect(decide('/admin', [])).toBe('/unauthorized')
    expect(decide('/admin/users', [Allow.User_View])).toBe('/unauthorized')
    expect(decide('/admin/notifications', [])).toBe('/unauthorized')
  })

  it('also asks for the screen permission', () => {
    expect(decide('/admin/seo', [Allow.Admin_Access])).toBe('/unauthorized')
    expect(decide('/admin/seo', [Allow.Admin_Access, Allow.Seo_View])).toBeNull()
    expect(decide('/admin', [Allow.Admin_Access])).toBeNull()
  })
})

const signedInWith = (...permissions: string[]): AuthState => ({
  isAuthenticated: true,
  user: {
    id: 'user-id',
    username: 'user',
    email: 'user@example.com',
    roles: [{ id: 'role-id', name: 'Role', permissions: permissions.map((name) => ({ id: name, name, displayName: name })) }],
  },
})

const signedOut: AuthState = { isAuthenticated: false, user: undefined }

describe('canOpenScreen', () => {
  it('opens an admin screen that no registry entry names only with Admin.Access', () => {
    expect(canOpenScreen(signedInWith(Allow.User_View), '/admin/notifications')).toBe(false)
    expect(canOpenScreen(signedInWith(Allow.User_View), '/admin/notifications/{id}')).toBe(false)
    expect(canOpenScreen(signedInWith(Allow.Admin_Access), '/admin/notifications')).toBe(true)
    expect(canOpenScreen(signedInWith(Allow.Admin_Access), '/admin/notifications/{id}')).toBe(true)
  })

  it.each(['/admin/users/{id}/update', '/admin/users/6f5c1f1e/update'])('asks for both Admin.Access and the permission of %s', (path) => {
    expect(canOpenScreen(signedInWith(Allow.User_Update), path)).toBe(false)
    expect(canOpenScreen(signedInWith(Allow.Admin_Access), path)).toBe(false)
    expect(canOpenScreen(signedInWith(Allow.Admin_Access, Allow.User_Update), path)).toBe(true)
  })

  it('opens the account screens to any signed-in account', () => {
    expect(canOpenScreen(signedInWith(), '/account/profile')).toBe(true)
  })

  it.each(['/admin', '/admin/users', '/admin/notifications', '/account/profile'])('refuses %s when nobody is signed in', (path) => {
    expect(canOpenScreen(signedOut, path)).toBe(false)
  })
})
