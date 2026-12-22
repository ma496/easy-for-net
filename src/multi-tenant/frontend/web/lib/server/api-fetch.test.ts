import { describe, expect, it } from 'vitest'
import { forwardedForHeaders, forwardedHostHeaders, isSharedCachedFetch, serverApiRequestHeaders } from './api-fetch'

describe('forwardedHostHeaders', () => {
  it('forwards the incoming host as X-Forwarded-Host', () => {
    expect(forwardedHostHeaders('acme.example.com')).toEqual({ 'X-Forwarded-Host': 'acme.example.com' })
  })

  it.each(['default.localhost:3000', 'App.Example.com:8443', 'localhost'])('copies the host %s verbatim, port and case included', (host) => {
    expect(forwardedHostHeaders(host)).toEqual({ 'X-Forwarded-Host': host })
  })

  it.each([null, undefined, ''])('sends no header when there is no incoming host (%s)', (host) => {
    expect(forwardedHostHeaders(host)).toEqual({})
  })
})

describe('forwardedForHeaders', () => {
  it('forwards the incoming chain verbatim as X-Forwarded-For', () => {
    expect(forwardedForHeaders('203.0.113.7, 10.0.1.5')).toEqual({ 'X-Forwarded-For': '203.0.113.7, 10.0.1.5' })
  })

  it.each([null, undefined, ''])('sends no header when the visitor arrived with none (%s)', (forwardedFor) => {
    expect(forwardedForHeaders(forwardedFor)).toEqual({})
  })
})

describe('isSharedCachedFetch', () => {
  it.each([
    [{ next: { revalidate: 300 } }, true],
    [{ next: { revalidate: false as const, tags: ['seo'] } }, true],
    [{ cache: 'force-cache' as const }, true],
    [{ next: { revalidate: 0 } }, false],
    [{ cache: 'no-store' as const }, false],
    [{ cache: 'no-store' as const, next: { revalidate: 300 } }, false],
    [{}, false],
  ])('%j is shared: %s', (init, shared) => {
    expect(isSharedCachedFetch(init)).toBe(shared)
  })
})

describe('serverApiRequestHeaders', () => {
  const incoming = { host: 'acme.localhost:3000', cookie: 'auth=abc', forwardedFor: null }
  const visitor = { ...incoming, forwardedFor: '203.0.113.7, 10.0.1.5' }

  it("forwards the visitor's host by default, and no cookies unless asked", () => {
    expect(serverApiRequestHeaders(incoming)).toEqual({ 'X-Forwarded-Host': 'acme.localhost:3000' })
  })

  it('forwards the cookies when asked', () => {
    expect(serverApiRequestHeaders(incoming, { forwardCookies: true })).toEqual({ 'X-Forwarded-Host': 'acme.localhost:3000', cookie: 'auth=abc' })
  })

  it("sends no host at all with forwardHost: false, so the API resolves none and answers for the platform", () => {
    expect(serverApiRequestHeaders(incoming, { forwardHost: false })).toEqual({})
    expect(serverApiRequestHeaders(incoming, { forwardHost: false, forwardCookies: true })).toEqual({ cookie: 'auth=abc' })
  })

  it("keeps the caller's own headers, but never lets one stand in for the visitor's host", () => {
    expect(serverApiRequestHeaders(incoming, { headers: { 'Accept-Language': 'fr', 'X-Forwarded-Host': 'other.example.com' } })).toEqual({
      'Accept-Language': 'fr',
      'X-Forwarded-Host': 'acme.localhost:3000',
    })
  })

  it('sends no cookie header when the visitor sent none', () => {
    expect(serverApiRequestHeaders({ host: null, cookie: null, forwardedFor: null }, { forwardCookies: true })).toEqual({})
  })

  it("passes the visitor's X-Forwarded-For on, so the API keys its limits on the visitor and not the web container", () => {
    expect(serverApiRequestHeaders(visitor)).toEqual({ 'X-Forwarded-Host': 'acme.localhost:3000', 'X-Forwarded-For': '203.0.113.7, 10.0.1.5' })
  })

  it('sends no X-Forwarded-For when the visitor arrived with none', () => {
    expect(serverApiRequestHeaders({ ...visitor, forwardedFor: undefined }, { forwardCookies: true })).toEqual({
      'X-Forwarded-Host': 'acme.localhost:3000',
      cookie: 'auth=abc',
    })
  })

  it('sends X-Forwarded-For with forwardHost: false too, since it says who the visitor is and not which host they asked for', () => {
    expect(serverApiRequestHeaders(visitor, { forwardHost: false })).toEqual({ 'X-Forwarded-For': '203.0.113.7, 10.0.1.5' })
  })

  it("never lets a caller's own X-Forwarded-For stand in for the visitor's", () => {
    expect(serverApiRequestHeaders(visitor, { headers: { 'X-Forwarded-For': '198.51.100.1' } })).toEqual({
      'X-Forwarded-Host': 'acme.localhost:3000',
      'X-Forwarded-For': '203.0.113.7, 10.0.1.5',
    })
  })
})
