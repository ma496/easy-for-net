import { getMatchedAuthUrl } from '@/auth-urls'
import { isAllowed, type AuthState } from './authentication-and-authorization'

/**
 * Where a guarded screen sends the visitor, decided on the locale-free path: nowhere while the account
 * info has not answered, to sign in (returning here) when it answered with no session, to
 * `/unauthorized` when the session lacks a permission the screen needs - `Admin.Access` for every admin
 * screen - and nowhere when it may open it. Pure, so the rule is testable without a router.
 */
export const decideGuardRedirect = (input: {
  path: string
  isSettled: boolean
  isAuthenticated: boolean
  isPermitted: (permissions: string[]) => boolean
}): string | null => {
  if (!input.isSettled) return null
  if (!input.isAuthenticated) {
    return `/signin?redirect=${encodeURIComponent(input.path)}`
  }
  const permissions = getMatchedAuthUrl(input.path)?.permissions
  if (permissions && permissions.length > 0 && !input.isPermitted(permissions)) {
    return '/unauthorized'
  }
  return null
}

/**
 * Whether the session may open the screen at the locale-free path, which may contain `{id}` as menu
 * entries do. The sidebar, the search and the breadcrumbs offer a screen only when this is true. It
 * asks {@link decideGuardRedirect}, so a menu and the guard cannot disagree; with nobody signed in it
 * refuses every screen.
 */
export const canOpenScreen = (authState: AuthState, path: string): boolean =>
  decideGuardRedirect({
    path,
    isSettled: true,
    isAuthenticated: authState.isAuthenticated && !!authState.user,
    isPermitted: (permissions) => isAllowed(authState, permissions),
  }) === null
