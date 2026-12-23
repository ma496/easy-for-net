'use client'

import { ErrorScreen, type RouteErrorProps } from '../_components/error-screen'

/**
 * Shown when a screen of the signed-in app fails, in the content column, so the sidebar and header stay.
 */
export default function AppError(props: RouteErrorProps) {
  return <ErrorScreen {...props} frame="content" />
}
