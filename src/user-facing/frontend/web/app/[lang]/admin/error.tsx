'use client'

import { useTranslation } from '@/i18n'
import { adminPath } from '@/lib/paths'
import { ErrorScreen, type RouteErrorProps } from '../_components/error-screen'

/**
 * Shown when an administration screen fails, in the content column, so the sidebar and header stay. Its way home is the dashboard, not the public home page.
 */
export default function AdminError(props: RouteErrorProps) {
  const { t } = useTranslation()

  return <ErrorScreen {...props} frame="content" homeHref={adminPath()} homeLabel={t('error.page.dashboard') || 'Go to dashboard'} />
}
