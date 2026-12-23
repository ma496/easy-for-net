'use client'

import { ErrorScreen, type RouteErrorProps } from '../_components/error-screen'

/**
 * Shown when a sign-in or account screen fails. Each of those picks its own frame inside this boundary, so none is left and the screen brings one.
 */
export default function AccountError(props: RouteErrorProps) {
  return <ErrorScreen {...props} frame="page" />
}
