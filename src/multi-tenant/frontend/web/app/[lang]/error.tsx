'use client'

import { ErrorScreen, type RouteErrorProps } from './_components/error-screen'

/**
 * Shown when a screen fails outside any shell, or a shell itself does: a full page of its own.
 * A failure in the root layout is caught by `app/global-error.tsx` instead.
 */
export default function RouteError(props: RouteErrorProps) {
  return <ErrorScreen {...props} frame="page" />
}
