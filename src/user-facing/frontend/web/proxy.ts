import { type NextRequest, NextResponse } from 'next/server'
import { hasAuthCookie } from '@/lib/utils/authentication-and-authorization'
import { devProxyRedirect } from '@/lib/utils/dev-proxy-redirect'
import { isAuthRequired } from './auth-urls'
import { decideLocaleRouting, i18nConfig, PREFERRED_LANGUAGE_COOKIE, SCOPE_LANGUAGE_COOKIE, SCOPE_LANGUAGES_COOKIE } from './i18n'
import { match as matchLocale } from '@formatjs/intl-localematcher'
import Negotiator from 'negotiator'
import { environment } from '@/config/environment'
import { buildContentSecurityPolicy, createNonce, CSP_REPORT_ONLY_HEADER, isHtmlDocumentRequest, NONCE_HEADER } from '@/lib/security/content-security-policy'

/**
 * Negotiates the best-matching locale for an incoming request from its `Accept-Language` header
 * against the configured locales, falling back to the default locale.
 */
function negotiateLocale(request: NextRequest): string | undefined {
  // Negotiator expects plain object so we need to transform headers
  const negotiatorHeaders: Record<string, string> = {}
  request.headers.forEach((value, key) => (negotiatorHeaders[key] = value))

  // A request without Accept-Language (crawlers, health probes, curl) negotiates to the wildcard `*`,
  // which is no language tag and makes matchLocale throw - so it and anything malformed fall through
  // to the default instead of failing the request.
  const languages = new Negotiator({ headers: negotiatorHeaders }).languages().filter((language: string) => language !== '*')
  const locales: string[] = [...i18nConfig.locales]
  try {
    return matchLocale(languages, locales, i18nConfig.defaultLocale)
  } catch {
    return i18nConfig.defaultLocale
  }
}

/**
 * The report-only Content-Security-Policy for an HTML page, with a fresh nonce, or null for anything
 * else (an RSC payload, a prefetch, a route handler, a server action). The policy goes on the response
 * for the browser, and on the request too, with the nonce as `x-nonce`: Next reads the nonce from that
 * request header (`Content-Security-Policy` or, as here, `-Report-Only`) and attaches it to its own
 * scripts, and the root layout reads `x-nonce` for the inline scripts it renders.
 */
function pageSecurityPolicy(request: NextRequest): { nonce: string; policy: string } | null {
  if (!isHtmlDocumentRequest(request.method, request.headers)) return null
  const nonce = createNonce()
  const forwardedProto = request.headers.get('x-forwarded-proto')?.split(',')[0]?.trim()
  const policy = buildContentSecurityPolicy({
    nonce,
    isDevelopment: process.env.NODE_ENV === 'development',
    host: request.headers.get('host'),
    isHttps: (forwardedProto ? `${forwardedProto}:` : request.nextUrl.protocol) === 'https:',
    apiUrl: environment.apiUrl,
  })
  return { nonce, policy }
}

/**
 * Next.js middleware that handles three concerns: locale prefixing
 * (rewriting/redirecting to the right localized path) and authentication
 * gating (redirecting a request with no session to the signin page for the
 * admin area and the account screens - every other page is public),
 * and the report-only Content-Security-Policy on HTML pages.
 */
export async function proxy(request: NextRequest) {
  const pathname = request.nextUrl.pathname
  // Framework and API requests that reach this function are neither localized nor gated - only pages are.
  const isPagePath = !pathname.startsWith('/api') && !pathname.startsWith('/_next') && !pathname.startsWith('/assets') && !pathname.includes('favicon.ico')

  // 0. Development only: a page opened on `next dev`'s own port cannot reach the API, so it is sent
  // to the same page through the dev proxy (`DEV_PROXY_PORT`, set by `pnpm dev`).
  if (process.env.NODE_ENV === 'development' && isPagePath && (request.method === 'GET' || request.method === 'HEAD')) {
    const target = devProxyRedirect(request.nextUrl, request.headers.get('host'), process.env.DEV_PROXY_PORT)
    if (target) return NextResponse.redirect(target)
  }

  // 1. Localization Logic
  const pathnameIsMissingLocale = i18nConfig.locales.every((locale) => !pathname.startsWith(`/${locale}/`) && pathname !== `/${locale}`)

  // `decideLocaleRouting` is the pure decision - the same function a test replays many hops of - so
  // everything here is just turning it into the NextResponse it calls for.
  const routing = decideLocaleRouting(
    pathname,
    i18nConfig.locales,
    i18nConfig.defaultLocale,
    {
      preferredLanguage: request.cookies.get(PREFERRED_LANGUAGE_COOKIE)?.value,
      scopeLanguage: request.cookies.get(SCOPE_LANGUAGE_COOKIE)?.value,
      scopeLanguages: request.cookies.get(SCOPE_LANGUAGES_COOKIE)?.value,
    },
    negotiateLocale(request),
  )

  const currentLocale = routing.locale
  if (routing.kind === 'redirect') {
    const target = new URL(routing.path, request.url)
    target.search = request.nextUrl.search
    return NextResponse.redirect(target)
  }

  // 2. Auth Logic
  // The auth rules are written against the logical, locale-free path, which is also what the sign-in
  // page is sent back to: a rewritten default-locale request already has no locale segment
  // (`/admin/users`), a prefixed one has it removed (`/fr/admin/users` -> `/admin/users`, `/fr` -> `/`).
  let pathToCheck = pathname
  if (!pathnameIsMissingLocale) {
    pathToCheck = pathname.replace(`/${currentLocale}`, '') || '/'
  }

  const isAuthenticated = await hasAuthCookie()

  if (isPagePath && isAuthRequired(pathToCheck) && !isAuthenticated) {
    let signinPath = '/signin'
    if (currentLocale !== i18nConfig.defaultLocale) {
      signinPath = `/${currentLocale}/signin`
    }
    const signinUrl = new URL(signinPath, request.url)
    signinUrl.searchParams.set('redirect', pathToCheck)
    return NextResponse.redirect(signinUrl)
  }

  // 3. The page itself: rewritten to its locale or passed through, an HTML one carrying the
  // report-only CSP and handing its nonce to the render.
  const csp = isPagePath ? pageSecurityPolicy(request) : null
  const requestHeaders = new Headers(request.headers)
  // Only the proxy names a nonce: one a client sent (as `x-nonce`, or inside a CSP request header Next
  // would read it from) never reaches a render, whatever the path.
  for (const name of [NONCE_HEADER, CSP_REPORT_ONLY_HEADER, 'content-security-policy']) requestHeaders.delete(name)
  if (csp) {
    requestHeaders.set(NONCE_HEADER, csp.nonce)
    requestHeaders.set(CSP_REPORT_ONLY_HEADER, csp.policy)
  }
  const init = { request: { headers: requestHeaders } }

  // Internal rewrite for the default locale
  const response = routing.kind === 'rewrite' && isPagePath ? NextResponse.rewrite(new URL(routing.path, request.url), init) : NextResponse.next(init)
  if (csp) response.headers.set(CSP_REPORT_ONLY_HEADER, csp.policy)
  return response
}

// Static files - `public/` and the app-root metadata files (`icon.svg`, `favicon.ico`, ...) - are
// served from the site root with no locale segment, so they must bypass locale routing; otherwise
// `/icon.svg` is rewritten or redirected to `/<locale>/icon.svg`, which does not exist. The generated
// Apple touch icon (`app/apple-icon.tsx`) is served at `/apple-icon` with no extension, so it is named.
export const config = {
  matcher: ['/((?!_next/static|_next/image|assets/|apple-icon$|.*\\.(?:ico|png|jpg|jpeg|gif|svg|webp|avif|txt|xml|webmanifest)$).*)'],
}
