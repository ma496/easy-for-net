import { describe, expect, it } from 'vitest'
import { buildContentSecurityPolicy, createNonce, cspReportUri, isHtmlDocumentRequest } from './content-security-policy'

/** The policy's directives, by name, as the browser splits them. */
const directives = (policy: string) => new Map(policy.split('; ').map((directive) => [directive.split(' ')[0], directive.split(' ').slice(1)]))

const policy = (overrides: Partial<Parameters<typeof buildContentSecurityPolicy>[0]> = {}) =>
  buildContentSecurityPolicy({ nonce: 'abc123==', isDevelopment: false, host: 'acme.example.com', isHttps: true, apiUrl: '/api', ...overrides })

describe('createNonce', () => {
  it('is base64 of 16 random bytes, in the form Next reads from the header', () => {
    const nonce = createNonce()

    expect(nonce).toMatch(/^[A-Za-z0-9+/]{22}==$/)
    expect(atob(nonce)).toHaveLength(16)
  })

  it('differs every time', () => {
    const nonces = new Set(Array.from({ length: 50 }, createNonce))

    expect(nonces.size).toBe(50)
  })
})

describe('buildContentSecurityPolicy', () => {
  it('lets scripts run only with the nonce, and the chunks they load', () => {
    expect(directives(policy()).get('script-src')).toEqual(["'self'", "'nonce-abc123=='", "'strict-dynamic'"])
  })

  it('writes the production policy in full', () => {
    expect(policy()).toBe(
      "default-src 'self'; script-src 'self' 'nonce-abc123==' 'strict-dynamic'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; " +
        "font-src 'self' data:; connect-src 'self' wss://acme.example.com; object-src 'none'; base-uri 'self'; form-action 'self'; " +
        "frame-ancestors 'none'; report-uri /api/security/csp-report",
    )
  })

  it('adds eval and the HMR socket in development', () => {
    const development = directives(policy({ isDevelopment: true, isHttps: false, host: 'app.localhost:3000' }))

    expect(development.get('script-src')).toContain("'unsafe-eval'")
    expect(development.get('connect-src')).toEqual(["'self'", 'ws://app.localhost:3000'])
  })

  it('allows no eval in production', () => {
    expect(policy()).not.toContain('unsafe-eval')
  })

  it('names the hub socket on the page scheme', () => {
    expect(directives(policy({ isHttps: false })).get('connect-src')).toEqual(["'self'", 'ws://acme.example.com'])
  })

  it.each([null, 'evil.com; script-src *', 'a b', 'host/path'])('names no socket for a host it cannot trust: %s', (host) => {
    expect(directives(policy({ host })).get('connect-src')).toEqual(["'self'"])
  })

  it('allows an absolute API base and its socket, and reports there', () => {
    const crossOrigin = directives(policy({ apiUrl: 'https://api.example.com/api/' }))

    expect(crossOrigin.get('connect-src')).toEqual(["'self'", 'wss://acme.example.com', 'https://api.example.com', 'wss://api.example.com'])
    expect(crossOrigin.get('report-uri')).toEqual(['https://api.example.com/api/security/csp-report'])
  })

  it('carries no directive a report-only policy ignores', () => {
    expect(policy()).not.toContain('upgrade-insecure-requests')
  })
})

describe('cspReportUri', () => {
  it.each([
    [undefined, '/api/security/csp-report'],
    ['/api', '/api/security/csp-report'],
    ['/api/', '/api/security/csp-report'],
  ])('reports to the API base %s', (apiUrl, expected) => {
    expect(cspReportUri(apiUrl)).toBe(expected)
  })
})

describe('isHtmlDocumentRequest', () => {
  const html = 'text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8'

  it('is a browser navigation', () => {
    expect(isHtmlDocumentRequest('GET', new Headers({ accept: html }))).toBe(true)
  })

  it.each([
    ['a client-side navigation', 'GET', { accept: '*/*', rsc: '1' }],
    ['a prefetch', 'GET', { accept: html, rsc: '1', 'next-router-prefetch': '1' }],
    ['a browser prefetch', 'GET', { accept: html, purpose: 'prefetch' }],
    ['a server action', 'POST', { accept: 'text/x-component' }],
    ['a JSON fetch', 'GET', { accept: 'application/json' }],
    ['a request naming no type', 'GET', {}],
  ])('is not %s', (_, method, headers) => {
    expect(isHtmlDocumentRequest(method, new Headers(headers))).toBe(false)
  })
})
