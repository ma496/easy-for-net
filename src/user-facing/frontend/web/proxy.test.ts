import { NextRequest } from 'next/server'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { i18nConfig } from './i18n/config'

/**
 * The proxy's auth gate. Whether the request carries the auth cookie is the only input it reads
 * (`hasAuthCookie`, which reads `next/headers` and so has no request scope here), so that is what is
 * stubbed; locale routing runs for real.
 */
const auth = vi.hoisted(() => ({ signedIn: false }))

vi.mock('@/lib/utils/authentication-and-authorization', () => ({
  hasAuthCookie: async () => auth.signedIn,
}))

const { proxy, config } = await import('./proxy')

const origin = 'https://www.example.com'

/** A page request, as the browser sends it. */
const request = (path: string, headers: Record<string, string> = {}) => new NextRequest(new URL(path, origin), { headers: { 'accept-language': 'en', ...headers } })

/** Where a redirecting response sends the browser, as a path and query on the request's origin. */
const redirectTarget = (response: Response) => {
  const location = response.headers.get('location')
  if (!location) return null
  const url = new URL(location, origin)
  return `${url.pathname}${url.search}`
}

beforeEach(() => {
  auth.signedIn = false
})

describe('proxy auth gate', () => {
  it.each(['/', '/about', '/contact', '/signin', '/signin?redirect=%2Fadmin', '/signup'])('lets a visitor with no session through to %s', async (path) => {
    const response = await proxy(request(path))

    expect(response.headers.get('location')).toBeNull()
  })

  it.each([
    ['/admin', '/signin?redirect=%2Fadmin'],
    ['/admin/users', '/signin?redirect=%2Fadmin%2Fusers'],
    ['/account/profile', '/signin?redirect=%2Faccount%2Fprofile'],
  ])('sends a visitor with no session from %s to sign in, returning there afterwards', async (path, target) => {
    const response = await proxy(request(path))

    expect(response.status).toBe(307)
    expect(redirectTarget(response)).toBe(target)
  })

  // A project generated with English only routes no other locale, so there is nothing to prefix.
  const otherLocale = i18nConfig.locales.find((locale) => locale !== i18nConfig.defaultLocale)

  it.skipIf(!otherLocale)('names the screen asked for as the redirect, without its locale segment', async () => {
    expect(redirectTarget(await proxy(request(`/${otherLocale}/admin/users`, { cookie: `preferred-language=${otherLocale}` })))).toBe(`/${otherLocale}/signin?redirect=%2Fadmin%2Fusers`)
  })

  it.each(['/admin', '/admin/users', '/admin/users?page=2', '/account/profile'])('lets a request carrying the session through to %s', async (path) => {
    auth.signedIn = true

    const response = await proxy(request(path))

    expect(response.headers.get('location')).toBeNull()
  })
})

describe('proxy locale redirects', () => {
  // A project generated with English only routes no other locale, so there is nothing to prefix.
  const otherLocale = i18nConfig.locales.find((locale) => locale !== i18nConfig.defaultLocale)

  it('keeps the query when it moves a page to its own locale path', async () => {
    auth.signedIn = true

    expect(redirectTarget(await proxy(request(`/${i18nConfig.defaultLocale}/users?page=2&search=a%26b`)))).toBe('/users?page=2&search=a%26b')
  })

  it.skipIf(!otherLocale)('keeps the query when it adds the visitor\'s locale to the path', async () => {
    auth.signedIn = true

    expect(redirectTarget(await proxy(request('/users?page=2', { cookie: `preferred-language=${otherLocale}` })))).toBe(`/${otherLocale}/users?page=2`)
  })
})

describe('proxy matcher', () => {
  /** The matcher as Next applies it: anchored to the whole pathname. */
  const runsOn = (path: string) => new RegExp(`^${config.matcher[0]}$`).test(path)

  it.each(['/apple-icon', '/icon.svg', '/assets/images/flags/EN.svg', '/robots.txt'])('lets the static file %s bypass the proxy', (path) => {
    expect(runsOn(path)).toBe(false)
  })

  it.each(['/apple-iconx/admin', '/apple-icon/admin', '/en/apple-icon', '/admin', '/en/account/profile', '/'])('runs on %s', (path) => {
    expect(runsOn(path)).toBe(true)
  })
})

describe('proxy content security policy', () => {
  /** A browser navigation to a page: it accepts HTML. */
  const navigation = (path: string, headers: Record<string, string> = {}) =>
    request(path, { accept: 'text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8', ...headers })

  const policyOf = (response: Response) => response.headers.get('content-security-policy-report-only')
  const nonceOf = (policy: string | null) => policy?.match(/'nonce-([^']+)'/)?.[1]

  it('sends a report-only policy with a nonce on an HTML page, and enforces nothing', async () => {
    const policy = policyOf(await proxy(navigation('/signin')))

    expect(policy).toContain("script-src 'self' 'nonce-")
    expect(policy).toContain('report-uri /api/security/csp-report')
    expect(nonceOf(policy)).toMatch(/^[A-Za-z0-9+/]{22}==$/)
  })

  it('hands the same nonce and policy to the render, where Next and the root layout read them', async () => {
    const response = await proxy(navigation('/signin'))
    const policy = policyOf(response)

    expect(response.headers.get('x-middleware-request-x-nonce')).toBe(nonceOf(policy))
    expect(response.headers.get('x-middleware-request-content-security-policy-report-only')).toBe(policy)
    expect(response.headers.get('content-security-policy')).toBeNull()
  })

  it('makes a fresh nonce for every request', async () => {
    const first = nonceOf(policyOf(await proxy(navigation('/signin'))))
    const second = nonceOf(policyOf(await proxy(navigation('/signin'))))

    expect(first).toBeDefined()
    expect(second).not.toBe(first)
  })

  it.each([
    ['a client-side navigation', () => request('/signin', { accept: '*/*', rsc: '1' })],
    ['a router prefetch', () => navigation('/signin', { rsc: '1', 'next-router-prefetch': '1' })],
    ['a JSON fetch', () => request('/signin', { accept: 'application/json' })],
    ['an API request', () => navigation('/api/account/get-info')],
    ['a build asset', () => navigation('/_next/static/chunks/main.js')],
  ])('sends no policy on %s', async (_, build) => {
    const response = await proxy(build())

    expect(policyOf(response)).toBeNull()
    expect(response.headers.get('x-middleware-request-x-nonce')).toBeNull()
  })

  it.each([
    ['a client-side navigation', () => request('/signin', { accept: '*/*', rsc: '1' })],
    ['an API request', () => navigation('/api/account/get-info')],
    ['a build asset', () => navigation('/_next/static/chunks/main.js')],
  ])('never passes on a nonce or CSP request header the client sent, on %s', async (_, build) => {
    const sent = build()
    sent.headers.set('x-nonce', 'chosen-by-client')
    sent.headers.set('content-security-policy', "script-src 'nonce-chosen-by-client'")
    sent.headers.set('content-security-policy-report-only', "script-src 'nonce-chosen-by-client'")

    const response = await proxy(sent)
    const passedOn = response.headers.get('x-middleware-override-headers')?.split(',') ?? []

    expect(passedOn).not.toContain('x-nonce')
    expect(passedOn).not.toContain('content-security-policy')
    expect(passedOn).not.toContain('content-security-policy-report-only')
  })

  it('replaces a nonce the client sent on an HTML page with its own', async () => {
    const response = await proxy(navigation('/signin', { 'x-nonce': 'chosen-by-client' }))

    expect(response.headers.get('x-middleware-request-x-nonce')).toBe(nonceOf(policyOf(response)))
  })

  it('sends no policy on a redirect to sign in', async () => {
    const response = await proxy(navigation('/account/profile'))

    expect(response.status).toBe(307)
    expect(policyOf(response)).toBeNull()
  })
})
