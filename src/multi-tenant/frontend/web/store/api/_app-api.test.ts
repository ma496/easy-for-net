import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest'
import type { BaseQueryApi } from '@reduxjs/toolkit/query'

// `fetchBaseQuery` builds a `Request` from the base URL, and Node has no page origin to resolve `/api`
// against, so the test points the app at an absolute address before the module reads it.
vi.hoisted(() => {
  process.env.NEXT_PUBLIC_API_URL = 'http://api.test/api'
})

// Stand-ins for what the base query does on its way out, so a test can see whether it signed the user
// out - and so this test does not pull in the slices' wider imports.
vi.mock('../slices/authSlice', () => ({
  signout: () => ({ type: 'auth/signout' }),
  setUserInfo: (payload: unknown) => ({ type: 'auth/setUserInfo', payload }),
}))
vi.mock('../signed-out-navigation', () => ({
  signinRedirectAfterFailedRefresh: () => null,
}))

type BaseQueryModule = typeof import('./_app-api')
let baseQueryWithReauth: BaseQueryModule['baseQueryWithReauth']

beforeAll(async () => {
  ;({ baseQueryWithReauth } = await import('./_app-api'))
})

afterEach(() => {
  vi.unstubAllGlobals()
})

/** A JSON response with the given status, body and headers. */
const json = (status: number, body: unknown, headers: Record<string, string> = {}): Response =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json', ...headers } })

/** The API's answer to a rate-limited request, as the limiter writes it. */
const tooManyRequests = (headers: Record<string, string> = {}): Response =>
  json(429, { title: 'Too Many Requests', status: 429, errors: [{ name: '', code: 'tooManyRequests', reason: 'Too many requests.' }] }, headers)

/**
 * Answers each fetch by the path it asks for, in order per path, and records every action the base
 * query dispatches - which is how a test sees a sign-out.
 */
const run = async (url: string, answers: Record<string, Response[]>) => {
  vi.stubGlobal(
    'fetch',
    vi.fn(async (request: Request) => {
      const path = new URL(request.url).pathname
      const next = answers[path]?.shift()
      if (!next) throw new Error(`Unexpected request to ${path}`)
      return next
    }),
  )
  const dispatch = vi.fn()
  const controller = new AbortController()
  const api = {
    signal: controller.signal,
    abort: () => controller.abort(),
    dispatch,
    getState: () => ({ auth: { user: { id: 'user-1' } } }),
    extra: undefined,
    endpoint: 'test',
    type: 'query',
  } as unknown as BaseQueryApi
  const result = await baseQueryWithReauth(url, api, {})
  const actions = dispatch.mock.calls.map(([action]) => (action as { type: string }).type)
  return { result, actions }
}

describe('baseQueryWithReauth', () => {
  it('keeps the user signed in when the refresh answers 429, and returns that 429 with its wait', async () => {
    const { result, actions } = await run('/roles', {
      '/api/roles': [json(401, { status: 401 })],
      '/api/account/refresh-token': [tooManyRequests({ 'Retry-After': '30' })],
    })

    expect(actions).not.toContain('auth/signout')
    expect(result.error?.status).toBe(429)
    expect((result.error as { data: Record<string, unknown> }).data).toMatchObject({ retryAfter: '30', errors: [{ code: 'tooManyRequests' }] })
  })

  it('signs the user out when the refresh is refused for any other reason', async () => {
    const { result, actions } = await run('/roles', {
      '/api/roles': [json(401, { status: 401 })],
      '/api/account/refresh-token': [json(401, { status: 401 })],
    })

    expect(actions).toContain('auth/signout')
    expect(result.error?.status).toBe(401)
  })

  it('carries the Retry-After of a 429 in the error body', async () => {
    const { result, actions } = await run('/account/token', {
      '/api/account/token': [tooManyRequests({ 'Retry-After': '42' })],
    })

    expect(actions).toEqual([])
    expect(result.error?.status).toBe(429)
    expect((result.error as { data: Record<string, unknown> }).data).toMatchObject({ retryAfter: '42', errors: [{ code: 'tooManyRequests' }] })
  })

  it('leaves a 429 without Retry-After as the API sent it', async () => {
    const { result } = await run('/account/token', {
      '/api/account/token': [tooManyRequests()],
    })

    expect(result.error?.status).toBe(429)
    expect((result.error as { data: Record<string, unknown> }).data).not.toHaveProperty('retryAfter')
  })
})
