import { AppLoading } from '@/components/layouts'

/**
 * Server-rendered loading UI shown while a sign-in or account screen is resolving; `AuthGuard` shows the same
 * loader, so nothing jumps between them. It lives on this group: a `loading.tsx` on `[lang]` or on `(site)`
 * would start the response before a page's `notFound()` and turn a 404 into a 200.
 */
const loading = () => {
  return <AppLoading />
}

export default loading
