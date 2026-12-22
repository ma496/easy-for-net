import { AppLoading } from '@/components/layouts'

/**
 * Server-rendered loading UI shown while a sign-in or account screen is resolving. It lives in the
 * route group rather than on `[lang]`, for the reason `(app)/loading.tsx` gives.
 */
const loading = () => {
  return <AppLoading />
}

export default loading
