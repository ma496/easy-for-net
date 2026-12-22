'use client'
import { PropsWithChildren, useContext, useEffect, useState } from 'react'
import { useAppDispatch, useAppSelector } from '@/store/hooks'
import { toggleRTL, toggleTheme, setDarkMode, setUserInfo } from '@/store/slices'
import { AppLoading, ServiceUnavailableView, TranslationContext } from '@/components/layouts'
import { i18nConfig, Locale } from '@/i18n'
import { useLazyGetUserInfoQuery } from './store/api/identity'
import { isAllowed, isPathAvailable, isTenantScopedPath, isUnmatchedRouteSegment, isWithoutUsableTenant, resolvePlatformLanding } from './lib/utils'
import { usePathname, useRouter, useSelectedLayoutSegment } from 'next/navigation'
import { getMatchedAuthUrl } from './auth-urls'
import { CookieConsentDialog } from '@/components/custom'
import { useCookieConsent } from '@/hooks'
import defaultThemeConfig from '@/theme.config'

/**
 * Interactive client-side root component that loads the authenticated user, applies the persisted theme and direction, keeps the caller off screens they may not open - whether for want of a
 * permission or of a usable tenant - and conditionally renders the cookie consent dialog.
 */
function App({ children }: PropsWithChildren) {
  const themeConfig = useAppSelector((state) => state.theme)
  const dispatch = useAppDispatch()
  const pathname = usePathname()
  const router = useRouter()
  // A URL matching no screen renders the 404 view straight away, past the account-info wait and the
  // guards below, so the catch-all's `notFound()` runs on the server and the response is a real 404.
  const isUnmatchedPath = isUnmatchedRouteSegment(useSelectedLayoutSegment())
  const authState = useAppSelector((state) => state.auth)
  const isServiceUnavailable = useAppSelector((state) => state.serviceAvailability.isUnavailable)
  const dictionary = useContext(TranslationContext)
  const [isLoading, setIsLoading] = useState(true)
  // Whether this document's own first read of the account info has answered. Not the query's `isLoading`:
  // the entry is shared with every other `getUserInfo()` call, and one made after a sign-in on an
  // anonymous page (whose entry holds only the 401, no data) reports it loading again - which would
  // swap the sign-in page for the loader, unmount the form mid-submit and remount it before it leaves.
  const [isUserInfoSettled, setIsUserInfoSettled] = useState(false)
  const [getUserInfo] = useLazyGetUserInfoQuery()
  const { showDialog: showConsentDialog, isLoading: consentLoading, accept, decline } = useCookieConsent()

  useEffect(() => {
    const fetchUserInfo = async () => {
      const result = await getUserInfo()
      if (result.data) {
        dispatch(setUserInfo(result.data))
      }
      setIsUserInfoSettled(true)
    }
    fetchUserInfo()
  }, [getUserInfo, dispatch])

  useEffect(() => {
    if (isServiceUnavailable) return
    if (!isUserInfoSettled) return
    if (isUnmatchedPath) return

    if (!authState.isAuthenticated || !authState.user) return

    const pathSegment = pathname.split('/')[1]
    const lang = i18nConfig.locales.includes(pathSegment as Locale) ? pathSegment : i18nConfig.defaultLocale
    const pathToCheck = i18nConfig.locales.includes(pathSegment as Locale) ? pathname.replace(`/${lang}`, '') || '/' : pathname
    // Every redirect below is decided on the locale-stripped path and put back behind the locale segment here, so a guard never drops the user out of the language they are reading the app in.
    const localized = (target: string) => (lang === i18nConfig.defaultLocale ? target : `/${lang}${target}`)
    // Typed routes cannot know a path that is only composed once the locale segment is put back, so
    // the resolved href is passed untyped - the escape hatch `useLocalizedRouter` uses for the same reason.
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    const go = (target: string) => router.replace(localized(target) as any)

    // A platform administrator acting in no tenant needs none: users, roles and notifications answer about the platform's own, and the tenants screens and the dashboard read no tenant data, so the
    // lack of a selection never sends them to the tenant picker (`/select-tenant`). Only a screen that genuinely needs a tenant - one not listed in tenant-routing - lands them on the dashboard instead. A tenant
    // of theirs is another address, which the user menu links to.
    const platformLanding = resolvePlatformLanding(authState.user)
    if (platformLanding && !isPathAvailable(authState.user, pathToCheck)) {
      go(platformLanding)
      return
    }

    // Opening a screen that only means anything inside a tenant while the session names none - because the tenant it was working in was suspended, deleted or left, and the last renewal dropped it -
    // lands on the tenant picker (`/select-tenant`), which links to the tenants still theirs at their own addresses, instead of a tenant-scoped screen with no tenant behind it. The renewal re-reads the account
    // info, which is how the state below comes to be seen at all. Account self-service, the platform tenancy screens, /unauthorized and the public routes are not tenant-scoped, so they stay
    // reachable throughout.
    if (isTenantScopedPath(pathToCheck) && !platformLanding && isWithoutUsableTenant(authState.user)) {
      go('/select-tenant')
      return
    }

    // A screen belonging to the other scope is not a refusal but a wrong turn, so it lands on the dashboard rather than on /unauthorized: the permissions the platform's own screens declare are
    // platform-scoped and a tenant session never carries them, so a caller acting in a tenant is not short of a grant anybody could give them; a link that opened the other scope's
    // screen is answered with the dashboard of the scope this host gives.
    if (!platformLanding && !isPathAvailable(authState.user, pathToCheck)) {
      go('/')
      return
    }

    const matchedUrl = getMatchedAuthUrl(pathToCheck)
    if (matchedUrl?.permissions && matchedUrl.permissions.length > 0 && !isAllowed(authState, matchedUrl.permissions)) {
      go('/unauthorized')
    }
  }, [pathname, authState, isUserInfoSettled, isServiceUnavailable, isUnmatchedPath, router, dispatch])

  useEffect(() => {
    dispatch(toggleTheme(localStorage.getItem('theme') || defaultThemeConfig.theme))

    // eslint-disable-next-line react-hooks/set-state-in-effect
    setIsLoading(false)
  }, [dispatch])

  useEffect(() => {
    if (isLoading) return

    const applyTheme = () => {
      const isDark = themeConfig.theme === 'dark' || (themeConfig.theme === 'system' && window.matchMedia('(prefers-color-scheme: dark)').matches)
      dispatch(setDarkMode(isDark))
      document.documentElement.classList.toggle('dark', isDark)
    }

    localStorage.setItem('theme', themeConfig.theme)
    localStorage.setItem('rtlClass', themeConfig.rtlClass)
    document.documentElement.setAttribute('dir', themeConfig.rtlClass || 'ltr')
    applyTheme()

    const mediaQuery = window.matchMedia('(prefers-color-scheme: dark)')
    if (themeConfig.theme === 'system') mediaQuery.addEventListener('change', applyTheme)
    return () => mediaQuery.removeEventListener('change', applyTheme)
  }, [dispatch, isLoading, themeConfig.rtlClass, themeConfig.theme])

  useEffect(() => {
    // The served culture's own RTL flag decides direction, so a tenant or platform override of the
    // enabled languages is honoured exactly as the server resolved it. Until the dictionary names a
    // served language - the empty fallback the provider starts with - direction falls back to
    // left-to-right.
    const servedLanguage = dictionary.languages.find((language) => language.code === dictionary.culture)
    dispatch(toggleRTL(servedLanguage?.isRtl ? 'rtl' : 'ltr'))
  }, [dispatch, dictionary.culture, dictionary.languages])

  return (
    <div className="relative min-h-screen bg-background font-sans text-sm text-foreground antialiased">
      {isServiceUnavailable ? <ServiceUnavailableView /> : isUnmatchedPath ? children : isLoading || !isUserInfoSettled ? <AppLoading /> : children}
      {!isServiceUnavailable && showConsentDialog && !consentLoading && <CookieConsentDialog isOpen={true} onAccept={accept} onDecline={decline} />}
    </div>
  )
}

export default App
