'use client'

import { useEffect } from 'react'
import { useRouter } from 'next/navigation'
import { environment } from '@/config'
import { decideVersion, nextReconnectDelayMs, parseVersionEventData, translationChangesUrl } from '@/i18n'

/**
 * Development only: refreshes the open page when a shipped translation file is saved, so an edit shows
 * without reloading by hand. Mounted once, inside the translation provider, only when the root layout is
 * rendered by `next dev`.
 *
 * **Stream.** One `EventSource` to the API's `/localization/resources/changes`, same-origin through the
 * development proxy. Each `version` event goes through `decideVersion`: the first one, and a different one
 * later, call `router.refresh()` - a soft refresh that re-renders the server components, so the root layout
 * fetches the dictionary again while client state is kept - and the same one again is a heartbeat. The first
 * refreshes because a file may have been saved after the page was rendered and before the stream opened.
 *
 * **Reconnecting.** An `error` - the API restarting, or a 404 where the stream is not served - closes the
 * stream, and it is reopened after `nextReconnectDelayMs` (1 s doubling, capped at 30 s), reset by the
 * next event read. EventSource's own retry is never relied on. The last version seen survives a reopen,
 * so an API that came back with edited files refreshes the page on its first event.
 *
 * **Hidden tabs.** The stream is closed while the tab is hidden and reopened when it is visible again, so
 * many open tabs do not use up the browser's connections to the host.
 *
 * **Opening.** The first open is deferred by a zero timeout, so React's development double mount clears
 * the first timer before it fires and never opens two streams. Unmounting closes everything.
 */
export const TranslationReloader = () => {
  const router = useRouter()

  useEffect(() => {
    if (typeof window === 'undefined' || typeof EventSource === 'undefined') return

    const url = translationChangesUrl(environment.apiUrl)
    let disposed = false
    let source: EventSource | undefined
    let openTimer: ReturnType<typeof setTimeout> | undefined
    let attempt = 0
    let lastVersion: string | null = null

    const closeStream = () => {
      source?.close()
      source = undefined
    }

    const cancelOpen = () => {
      clearTimeout(openTimer)
      openTimer = undefined
    }

    const scheduleOpen = (delayMs: number) => {
      if (disposed || source || openTimer !== undefined) return
      openTimer = setTimeout(open, delayMs)
    }

    function open() {
      openTimer = undefined
      if (disposed || source || document.hidden) return

      const stream = new EventSource(url)
      source = stream

      stream.addEventListener('version', (event) => {
        if (disposed || source !== stream) return
        const version = parseVersionEventData((event as MessageEvent).data)
        if (version === null) return
        attempt = 0
        const decision = decideVersion(lastVersion, version)
        lastVersion = decision.last
        if (decision.refresh) router.refresh()
      })

      stream.addEventListener('error', () => {
        if (disposed || source !== stream) return
        closeStream()
        scheduleOpen(nextReconnectDelayMs(attempt++))
      })
    }

    const onVisibilityChange = () => {
      if (document.hidden) {
        cancelOpen()
        closeStream()
      } else {
        scheduleOpen(0)
      }
    }

    document.addEventListener('visibilitychange', onVisibilityChange)
    scheduleOpen(0)

    return () => {
      disposed = true
      document.removeEventListener('visibilitychange', onVisibilityChange)
      cancelOpen()
      closeStream()
    }
  }, [router])

  return null
}
