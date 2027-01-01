'use client'
import { PropsWithChildren, useContext, useEffect, useState } from 'react'
import { useAppDispatch, useAppSelector } from '@/store/hooks'
import { toggleRTL, toggleTheme, setDarkMode, setUserInfo } from '@/store/slices'
import { AppLoading, ServiceUnavailableView, TranslationContext } from '@/components/layouts'
import { localeFromPathname, withLocale, withoutLocale } from '@/i18n'
import { useLazyGetUserInfoQuery } from './store/api/identity'
import { isUnmatchedRouteSegment, screenRedirect } from './lib/utils'
import { usePathname, useRouter, useSelectedLayoutSegment } from 'next/navigation'
import { CookieConsentDialog } from '@/components/custom'
import { useCookieConsent } from '@/hooks'
import defaultThemeConfig from '@/theme.config'

/**
 * Interactive client-side root component that loads the authenticated user, applies the persisted theme and direction, keeps the caller off screens they may not open
 * (`screenRedirect`) and conditionally renders the cookie consent dialog.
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

    // Decided on the path without its locale segment, which is put back on the destination, so a redirect never drops the user out of the language they are reading the app in.
    const destination = screenRedirect(authState, withoutLocale(pathname))
    if (destination === null) return

    // Typed routes cannot know a path that is only composed once the locale segment is put back, so
    // the resolved href is passed untyped - the escape hatch `useLocalizedRouter` uses for the same reason.
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    router.replace(withLocale(destination, localeFromPathname(pathname)) as any)
  }, [pathname, authState, isUserInfoSettled, isServiceUnavailable, isUnmatchedPath, router])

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
