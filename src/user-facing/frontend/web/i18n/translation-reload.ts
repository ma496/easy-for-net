/**
 * Decisions for the development-only translation reloader: whether a version the API announces means
 * the page's dictionary is stale, how long to wait before reopening a stream that failed, and how to read
 * an event's data. Pure functions, so the rules can be tested without a clock, a stream or a router.
 *
 * The API announces the version of the translations it serves on connect, after each reload that changed
 * them, and as a heartbeat. The version is opaque: only "same" or "different" means anything.
 */

/** The delay before the first reopen of a failed stream. */
export const TRANSLATION_RELOAD_BASE_DELAY_MS = 1_000

/** No reopen ever waits longer than this. */
export const TRANSLATION_RELOAD_MAX_DELAY_MS = 30_000

/** The outcome of one announced version: whether to refresh, and the version to compare the next one with. */
export interface TranslationVersionDecision {
  refresh: boolean
  last: string
}

/**
 * Decides what one announced version means, given the last version this page saw (`null` when it has
 * seen none). The first version refreshes: nothing says which version the page was rendered with, so a file
 * saved between the render and the first event would otherwise stay unseen until the next edit. The cost is
 * one extra soft refresh per page load. A version that differs from the last one - including the first one
 * after a reconnect, as when the API restarted with edited files - refreshes; the same version again (a
 * heartbeat) does not.
 */
export function decideVersion(last: string | null, received: string): TranslationVersionDecision {
  return { refresh: last !== received, last: received }
}

/**
 * The delay before reopening the stream after `attempt` failures in a row: 1 s, doubling on each
 * failure, capped at {@link TRANSLATION_RELOAD_MAX_DELAY_MS}. A negative or non-finite attempt counts as 0.
 */
export function nextReconnectDelayMs(attempt: number): number {
  const failures = Number.isFinite(attempt) && attempt > 0 ? Math.floor(attempt) : 0
  // 2 ** 1024 is Infinity, which Math.min turns back into the cap, so a very long outage is safe.
  return Math.min(TRANSLATION_RELOAD_MAX_DELAY_MS, TRANSLATION_RELOAD_BASE_DELAY_MS * 2 ** failures)
}

/**
 * Reads the version out of a `version` event's data (`{"version":"<hex>"}`), or answers `null` for
 * anything else - data that is not JSON, not an object, or has no non-empty string `version` - so a
 * malformed event is ignored rather than read as a change.
 */
export function parseVersionEventData(data: unknown): string | null {
  if (typeof data !== 'string') return null
  let parsed: unknown
  try {
    parsed = JSON.parse(data)
  } catch {
    return null
  }
  if (typeof parsed !== 'object' || parsed === null || Array.isArray(parsed)) return null
  const version = (parsed as { version?: unknown }).version
  return typeof version === 'string' && version.length > 0 ? version : null
}

/** The address of the API's translation-change stream under the browser's API base URL (`/api` by default). */
export function translationChangesUrl(apiUrl: string): string {
  return `${apiUrl.replace(/\/+$/, '')}/localization/resources/changes`
}
