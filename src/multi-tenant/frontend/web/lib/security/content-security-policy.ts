/**
 * The Content-Security-Policy the proxy sends on every HTML page, report-only for now: a browser
 * reports what the policy would block to the API and blocks nothing. Enforcing it is a later change,
 * once the reports are clean - it is then the header's name that changes, not the policy.
 */

/** The response header the policy is sent under while it only reports. */
export const CSP_REPORT_ONLY_HEADER = 'Content-Security-Policy-Report-Only'

/**
 * The request header the proxy hands the nonce to the page render in; the root layout reads it with
 * `headers()` and gives it to the inline scripts it renders itself.
 */
export const NONCE_HEADER = 'x-nonce'

/** Where browsers send violation reports: the API's anonymous report endpoint, on the browser's API base. */
export const cspReportUri = (apiUrl: string | undefined): string => `${(apiUrl || '/api').replace(/\/+$/, '')}/security/csp-report`

/**
 * A fresh nonce for one response: 16 random bytes, base64 - unpredictable, and in the character set
 * Next looks for (`'nonce-…'`) when it attaches the nonce to its own scripts.
 */
export const createNonce = (): string => {
  const bytes = crypto.getRandomValues(new Uint8Array(16))
  return btoa(String.fromCharCode(...bytes))
}

/**
 * Whether a request is the browser asking for an HTML document - a navigation or a reload of a page -
 * rather than a client-side navigation or prefetch (`RSC`, `Next-Router-Prefetch`: an RSC payload,
 * not HTML), a server action or route handler (not GET), or a `fetch` that does not accept HTML.
 * Only such a request gets the policy and a nonce.
 */
export const isHtmlDocumentRequest = (method: string, headers: Headers): boolean => {
  if (method !== 'GET' && method !== 'HEAD') return false
  if (headers.has('rsc') || headers.has('next-router-prefetch') || headers.get('purpose') === 'prefetch') return false
  return (headers.get('accept') ?? '').includes('text/html')
}

/** A `Host` header value that is only a host name or address and an optional port - nothing that could end a directive. */
const SAFE_HOST = /^(?:[a-z0-9.-]+|\[[0-9a-f:.]+\])(?::\d{1,5})?$/i

/** What the policy is built from. */
export interface ContentSecurityPolicyInput {
  /** The response's nonce, from {@link createNonce}. */
  nonce: string
  /** `next dev`: React's dev build needs `eval`, and the page talks to `next dev`'s HMR socket. */
  isDevelopment: boolean
  /** The host the visitor typed (`Host`), for the same-origin WebSocket sources; omitted when malformed. */
  host: string | null
  /** Whether the page was served over HTTPS (after the reverse proxy), which picks `wss:` over `ws:`. */
  isHttps: boolean
  /** The browser's API base (`environment.apiUrl`): relative by default, an absolute one adds its origin. */
  apiUrl: string | undefined
}

/** The origin of an absolute API URL, with its WebSocket twin for the hub; nothing for the default same-origin `/api`. */
const apiOriginSources = (apiUrl: string | undefined): string[] => {
  if (!apiUrl || !/^https?:\/\//i.test(apiUrl)) return []
  try {
    const { origin, protocol, host } = new URL(apiUrl)
    return [origin, `${protocol === 'https:' ? 'wss' : 'ws'}://${host}`]
  } catch {
    return []
  }
}

/**
 * The policy, one line. Scripts run only with the nonce (`'strict-dynamic'` lets them load the chunks
 * they import, and makes `'self'` a fallback for browsers without CSP 3). Styles allow inline: React
 * `style` attributes, Emotion and the UI libraries insert them at run time, and a nonce beside
 * `'unsafe-inline'` would switch it off. Images and fonts are the app's own (next/font self-hosts),
 * plus the `data:` and `blob:` URLs uploads preview with. Connections are the same origin, where `/api`
 * and the `/hubs` WebSocket live - named explicitly as `ws(s)://<host>` too, since not every browser
 * counts a WebSocket as `'self'`.
 */
export const buildContentSecurityPolicy = ({ nonce, isDevelopment, host, isHttps, apiUrl }: ContentSecurityPolicyInput): string => {
  const safeHost = host && SAFE_HOST.test(host) ? host : null
  // The hub's socket on the page's own scheme; in development `next dev`'s HMR socket too, which the
  // dev proxy serves on the same host over plain `ws:`.
  const socketSchemes = new Set([isHttps ? 'wss' : 'ws', ...(isDevelopment ? ['ws'] : [])])
  const socketSources = safeHost ? [...socketSchemes].map((scheme) => `${scheme}://${safeHost}`) : []

  const directives: [string, ...string[]][] = [
    ['default-src', "'self'"],
    ['script-src', "'self'", `'nonce-${nonce}'`, "'strict-dynamic'", ...(isDevelopment ? ["'unsafe-eval'"] : [])],
    ['style-src', "'self'", "'unsafe-inline'"],
    ['img-src', "'self'", 'data:', 'blob:'],
    ['font-src', "'self'", 'data:'],
    ['connect-src', "'self'", ...socketSources, ...apiOriginSources(apiUrl)],
    ['object-src', "'none'"],
    ['base-uri', "'self'"],
    ['form-action', "'self'"],
    ['frame-ancestors', "'none'"],
    ['report-uri', cspReportUri(apiUrl)],
  ]

  return directives.map((directive) => directive.join(' ')).join('; ')
}
