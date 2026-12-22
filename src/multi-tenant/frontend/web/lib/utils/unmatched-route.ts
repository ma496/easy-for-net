/**
 * Whether the root layout's active child segment (`useSelectedLayoutSegment()` in a component the
 * `[lang]` layout renders) is the `[...missing]` catch-all, i.e. the URL matched no screen. Every real
 * screen lives in the `(app)` or `(auth)` route group, so any other child segment is the catch-all's
 * value; `unmatched-route.test.ts` keeps `app/[lang]` to that shape.
 *
 * `App` renders such a path's 404 view at once, past its wait for the account info and its redirects:
 * a view held back on the server is a page whose `notFound()` never runs before the response starts,
 * which would answer 200 instead of 404.
 */
export const isUnmatchedRouteSegment = (segment: string | null): boolean => segment !== null && !segment.startsWith('(')
