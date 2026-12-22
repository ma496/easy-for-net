import { readdirSync } from 'node:fs'
import { describe, expect, it } from 'vitest'
import { isUnmatchedRouteSegment } from './unmatched-route'

describe('isUnmatchedRouteSegment', () => {
  it.each(['(app)', '(auth)'])('is not the route group %s, where every screen lives', (segment) => {
    expect(isUnmatchedRouteSegment(segment)).toBe(false)
  })

  it('is not the locale root itself', () => {
    expect(isUnmatchedRouteSegment(null)).toBe(false)
  })

  it.each(['no-such-page', 'a/b/c', 'users/1/extra'])('is the catch-all value %s', (segment) => {
    expect(isUnmatchedRouteSegment(segment)).toBe(true)
  })

  // The rule above holds only while every screen sits in a route group: a screen added straight under
  // `app/[lang]` would be taken for the catch-all and skip the sign-in wait and the guards.
  it('matches app/[lang], whose only routed folder outside a group is the catch-all', () => {
    const folders = readdirSync(new URL('../../app/[lang]/', import.meta.url), { withFileTypes: true })
      .filter((entry) => entry.isDirectory() && !entry.name.startsWith('_') && !entry.name.startsWith('('))
      .map((entry) => entry.name)

    expect(folders).toEqual(['[...missing]'])
  })
})
