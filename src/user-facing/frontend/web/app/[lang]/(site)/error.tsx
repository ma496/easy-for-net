'use client'

import { ErrorScreen, type RouteErrorProps } from '../_components/error-screen'

/**
 * Shown when a public page fails, between the site's header and footer. The site's `<main>` has no padding of its own.
 */
export default function SiteError(props: RouteErrorProps) {
  return (
    <div className="px-6">
      <ErrorScreen {...props} frame="content" />
    </div>
  )
}
