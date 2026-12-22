import { environment } from '@/config'

/**
 * The headers that tell the API which host the visitor asked for: `X-Forwarded-Host` carrying the
 * incoming request's `host` verbatim, or nothing when there is no incoming host. The API resolves the
 * tenant from that host, so a request the Next.js server makes on a visitor's behalf - which reaches the
 * API on `API_INTERNAL_URL`, not on the visitor's host - must carry it to resolve the same tenant the
 * browser's own same-origin `/api` calls do.
 */
export function forwardedHostHeaders(host: string | null | undefined): Record<string, string> {
  return host ? { 'X-Forwarded-Host': host } : {}
}

/** Options for `serverApiFetch`: a plain `RequestInit`, plus what of the visitor's request to forward. */
export type ServerApiFetchInit = Omit<RequestInit, 'headers'> & {
  headers?: Record<string, string>
  /** Forward the incoming `cookie` header, so the API sees the visitor's own session. */
  forwardCookies?: boolean
  /**
   * Forward the visitor's host (the default), so the API resolves the tenant the browser's own calls
   * do. `false` sends none, so the API resolves no host at all - which is how a page asks for the
   * platform's own answer (its `platformUrl`) when the visitor's host names no tenant.
   */
  forwardHost?: boolean
}

/**
 * The headers that tell the API who the visitor is: `X-Forwarded-For` carrying the chain the Next.js
 * server received (Caddy sets it, and Traefik before it in a Coolify deployment), or nothing when there
 * was none. A server-side call reaches the API from the web container, so without it the API would key
 * its rate limits on that container and every visitor would share one budget. The API trusts the web
 * container as a private-network proxy and walks the chain back past its trusted hops to the visitor's
 * own public address, so an entry the visitor wrote themselves gets them no further than that address.
 */
export function forwardedForHeaders(forwardedFor: string | null | undefined): Record<string, string> {
  return forwardedFor ? { 'X-Forwarded-For': forwardedFor } : {}
}

/**
 * Whether Next keeps the fetch's response in its data cache and serves it to every visitor
 * (`force-cache`, or a `next.revalidate` other than `0`). Its request headers are part of that cache's
 * key, so such a fetch is made on no one visitor's behalf and carries no visitor's address: forwarding
 * one would give every address a cache entry of its own.
 */
export function isSharedCachedFetch({ cache, next }: Pick<RequestInit, 'cache' | 'next'>): boolean {
  if (cache === 'no-store' || cache === 'no-cache') return false
  if (cache === 'force-cache') return true
  return next?.revalidate !== undefined && next.revalidate !== 0
}

/** What of the visitor's request `serverApiRequestHeaders` copies, read off its headers. */
export interface IncomingRequestHeaders {
  host: string | null | undefined
  cookie: string | null | undefined
  /** The incoming `x-forwarded-for` chain, sent on whatever `forwardHost` says (see `forwardedForHeaders`). */
  forwardedFor: string | null | undefined
}

/**
 * The headers a server-side API call carries: the caller's own, then the visitor's host (unless
 * `forwardHost` is false), their `X-Forwarded-For` chain (whenever there is one: it says who the
 * visitor is, not which host they asked for, so `forwardHost` does not turn it off) and cookies (only
 * when `forwardCookies` is true). The visitor's headers come last, so a caller's own cannot stand in for
 * them. Pure, so which of the visitor's headers reach the API is testable without a request.
 */
export function serverApiRequestHeaders(
  incoming: IncomingRequestHeaders,
  { headers: extraHeaders, forwardCookies = false, forwardHost = true }: Pick<ServerApiFetchInit, 'headers' | 'forwardCookies' | 'forwardHost'> = {},
): Record<string, string> {
  const cookie = forwardCookies ? incoming.cookie : null

  return {
    ...extraHeaders,
    ...(forwardHost ? forwardedHostHeaders(incoming.host) : {}),
    ...forwardedForHeaders(incoming.forwardedFor),
    ...(cookie ? { cookie } : {}),
  }
}

/**
 * The one way the Next.js server calls the API: `path` (starting with `/`) on `API_INTERNAL_URL`, with
 * the incoming request's host forwarded (see `forwardedHostHeaders`) unless `forwardHost` is false, its
 * `X-Forwarded-For` chain (see `forwardedForHeaders`) unless the response is shared through Next's data
 * cache (see `isSharedCachedFetch`) and, when asked, its cookies.
 *
 * `next/headers` is loaded dynamically rather than imported at the top of the file, for the reason
 * `i18n/server.ts` gives: that module, which calls this, is re-exported from the `@/i18n` barrel client
 * components import, and a static import of a server-only API would put it in their module graph. The
 * `headers()` call also comes before `API_INTERNAL_URL` is read, so a prerender attempt stops on Next's
 * dynamic-usage signal first and `next build` never needs the variable.
 */
export async function serverApiFetch(path: string, { headers, forwardCookies = false, forwardHost = true, ...init }: ServerApiFetchInit = {}): Promise<Response> {
  const { headers: incomingHeaders } = await import('next/headers')
  const headerList = await incomingHeaders()

  const incoming: IncomingRequestHeaders = {
    host: headerList.get('host'),
    cookie: headerList.get('cookie'),
    forwardedFor: isSharedCachedFetch(init) ? null : headerList.get('x-forwarded-for'),
  }

  return fetch(`${environment.serverApiUrl}${path}`, {
    ...init,
    headers: serverApiRequestHeaders(incoming, { headers, forwardCookies, forwardHost }),
  })
}
