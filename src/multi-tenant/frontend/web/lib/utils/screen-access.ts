import { getMatchedAuthUrl } from '@/auth-urls'
import { isAllowed, type AuthState } from './authentication-and-authorization'
import { isPathAvailable, isTenantScopedPath, isWithoutUsableTenant } from './tenant-routing'

/**
 * Where an account goes instead of the screen at this path, or `null` when it may stay. The path
 * carries no locale segment, and may hold `{id}` in place of a record's id, as the menu entries do.
 *
 * The reasons are weighed in a fixed order, and the first that applies names the destination:
 *
 * 1. An ordinary account has no usable tenant and the screen needs one: the tenant picker, which
 *    links to the tenants still its own. A platform account needs no tenant, so it never goes there.
 * 2. It is a wrong-scope screen: the dashboard. The session could not carry the screen's permission
 *    whatever roles it was given, so this is a wrong turn rather than a refusal.
 * 3. The session lacks a permission the screen needs: `/unauthorized`.
 *
 * With nobody signed in there is no redirect: sending a visitor to sign in is the proxy's.
 */
export const screenRedirect = (state: AuthState, path: string): string | null => {
  if (!state.isAuthenticated || !state.user) return null

  if (isWithoutUsableTenant(state.user) && isTenantScopedPath(path)) return '/select-tenant'
  if (!isPathAvailable(state.user, path)) return '/'

  const permissions = getMatchedAuthUrl(path)?.permissions
  if (permissions?.length && !isAllowed(state, permissions)) return '/unauthorized'

  return null
}

/**
 * Whether somebody is signed in and may open the screen at this path, which is what a menu asks
 * before offering it. It is the root guard's own answer, so no entry leads to a redirect.
 */
export const canOpenScreen = (state: AuthState, path: string): boolean =>
  state.isAuthenticated && !!state.user && screenRedirect(state, path) === null
