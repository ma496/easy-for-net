import { describe, expect, it } from 'vitest'
import { decideVersion, nextReconnectDelayMs, parseVersionEventData, translationChangesUrl } from './translation-reload'

describe('decideVersion', () => {
  it('refreshes on the first version, since the page may have been rendered with an older one', () => {
    expect(decideVersion(null, 'a1')).toEqual({ refresh: true, last: 'a1' })
  })

  it('refreshes when a later version differs from the last one', () => {
    expect(decideVersion('a1', 'b2')).toEqual({ refresh: true, last: 'b2' })
  })

  it('does not refresh on a heartbeat repeating the last version', () => {
    expect(decideVersion('a1', 'a1')).toEqual({ refresh: false, last: 'a1' })
  })

  it('refreshes on the first event after a reconnect when the API came back with other translations', () => {
    const beforeRestart = decideVersion(null, 'a1')
    expect(decideVersion(beforeRestart.last, 'c3')).toEqual({ refresh: true, last: 'c3' })
  })
})

describe('nextReconnectDelayMs', () => {
  it('waits one second before the first reopen', () => {
    expect(nextReconnectDelayMs(0)).toBe(1_000)
  })

  it('doubles the delay on each failure in a row', () => {
    expect([1, 2, 3, 4].map(nextReconnectDelayMs)).toEqual([2_000, 4_000, 8_000, 16_000])
  })

  it('never waits longer than thirty seconds', () => {
    expect(nextReconnectDelayMs(5)).toBe(30_000)
    expect(nextReconnectDelayMs(2_000)).toBe(30_000)
  })

  it('treats a negative or non-finite attempt as the first', () => {
    expect(nextReconnectDelayMs(-3)).toBe(1_000)
    expect(nextReconnectDelayMs(Number.NaN)).toBe(1_000)
  })
})

describe('parseVersionEventData', () => {
  it('reads the version out of the event data', () => {
    expect(parseVersionEventData('{"version":"9f3c"}')).toBe('9f3c')
  })

  it('answers null for data that is not JSON', () => {
    expect(parseVersionEventData('not json')).toBeNull()
  })

  it('answers null for JSON that is not an object holding a non-empty string version', () => {
    for (const data of ['null', '"9f3c"', '[]', '{}', '{"version":""}', '{"version":42}']) {
      expect(parseVersionEventData(data)).toBeNull()
    }
  })

  it('answers null for data that is not a string', () => {
    expect(parseVersionEventData(undefined)).toBeNull()
  })
})

describe('translationChangesUrl', () => {
  it('appends the stream path to the API base URL', () => {
    expect(translationChangesUrl('/api')).toBe('/api/localization/resources/changes')
  })

  it('does not double a trailing slash on the base URL', () => {
    expect(translationChangesUrl('https://example.test/api/')).toBe('https://example.test/api/localization/resources/changes')
  })
})
