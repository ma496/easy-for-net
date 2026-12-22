'use client'

import { useCallback, useEffect, useRef, useState } from 'react'

/**
 * Whole seconds left until `until` (a `Date.now()` timestamp) at `now`, rounded up so the last
 * second still shows as 1 - and 0 once the deadline has passed or there is none.
 */
export const secondsLeftUntil = (until: number | null, now: number): number => (until === null ? 0 : Math.max(0, Math.ceil((until - now) / 1000)))

/**
 * The wait for a countdown label: whole minutes, rounded up, from a minute on, and seconds below it -
 * never `m:ss`, which reads as a clock rather than a wait.
 */
export const retryWait = (secondsLeft: number): { unit: 'minutes' | 'seconds'; value: number } =>
  secondsLeft >= 60 ? { unit: 'minutes', value: Math.ceil(secondsLeft / 60) } : { unit: 'seconds', value: secondsLeft }

/**
 * A countdown to the moment a refused request may be tried again. `start(seconds)` records a deadline
 * and returns it, and `secondsLeft` is recomputed from that deadline every second rather than counted
 * down, so a throttled background tab cannot make it drift. When it reaches 0 the countdown stops and
 * `onElapsed` runs; `stop()` ends it early without calling `onElapsed`.
 */
export function useRetryCountdown(onElapsed?: () => void) {
  const [until, setUntil] = useState<number | null>(null)
  const [secondsLeft, setSecondsLeft] = useState(0)
  const onElapsedRef = useRef(onElapsed)

  useEffect(() => {
    onElapsedRef.current = onElapsed
  })

  useEffect(() => {
    if (until === null) return
    const timer = setInterval(() => {
      const left = secondsLeftUntil(until, Date.now())
      setSecondsLeft(left)
      if (left === 0) {
        setUntil(null)
        onElapsedRef.current?.()
      }
    }, 1000)
    return () => clearInterval(timer)
  }, [until])

  const start = useCallback((seconds: number): number => {
    const deadline = Date.now() + seconds * 1000
    setUntil(deadline)
    setSecondsLeft(Math.ceil(seconds))
    return deadline
  }, [])

  const stop = useCallback(() => {
    setUntil(null)
    setSecondsLeft(0)
  }, [])

  return { secondsLeft, start, stop }
}
