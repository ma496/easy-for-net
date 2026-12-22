import { describe, expect, it } from 'vitest'
import { retryWait, secondsLeftUntil } from './use-retry-countdown'

describe('secondsLeftUntil', () => {
  it('rounds a part second up, so the last second still shows', () => {
    expect(secondsLeftUntil(10_000, 0)).toBe(10)
    expect(secondsLeftUntil(10_000, 1)).toBe(10)
    expect(secondsLeftUntil(10_000, 9_001)).toBe(1)
  })

  it('is 0 at and past the deadline, and with no deadline', () => {
    expect(secondsLeftUntil(10_000, 10_000)).toBe(0)
    expect(secondsLeftUntil(10_000, 60_000)).toBe(0)
    expect(secondsLeftUntil(null, 0)).toBe(0)
  })

  it('is read from the deadline, so a late tick never drifts', () => {
    // Ticks that fire late (a throttled tab) still land on the true time left.
    expect(secondsLeftUntil(30_000, 25_700)).toBe(5)
  })
})

describe('retryWait', () => {
  it('counts seconds below a minute', () => {
    expect(retryWait(59)).toEqual({ unit: 'seconds', value: 59 })
    expect(retryWait(1)).toEqual({ unit: 'seconds', value: 1 })
  })

  it('counts whole minutes, rounded up, from a minute on', () => {
    expect(retryWait(60)).toEqual({ unit: 'minutes', value: 1 })
    expect(retryWait(61)).toEqual({ unit: 'minutes', value: 2 })
    expect(retryWait(3600)).toEqual({ unit: 'minutes', value: 60 })
  })
})
