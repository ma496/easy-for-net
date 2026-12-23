'use client'

import type { ReactNode } from 'react'
import { ArrowLeft } from 'lucide-react'
import { useLocalizedRouter } from '@/hooks'
import { useTranslation } from '@/i18n'
import { Button } from '@/components/ui'
import { BrandMark } from './brand-mark'
import { SiteControls } from './site-controls'
import { StatusBody, type StatusBodyProps } from './status-body'

/** Props for the {@link StatusScreen} component: those of its {@link StatusBody}. */
interface StatusScreenProps extends Omit<StatusBodyProps, 'animate'> {
  /** Replaces the back button with another way on, such as a link to another site. */
  action?: ReactNode
}

/**
 * Full-page status view (not found, forbidden) with the site's top bar, an icon tile, the status code,
 * a title and message, and a back button that returns one step in the browser history - or the screen's own action in its place.
 */
export const StatusScreen = ({ action, ...body }: StatusScreenProps) => {
  const router = useLocalizedRouter()
  const { t } = useTranslation()

  return (
    <div className="relative flex min-h-screen flex-col overflow-hidden bg-background text-foreground">
      <div aria-hidden="true" className="pointer-events-none absolute inset-0 bg-[radial-gradient(ellipse_at_top,var(--color-primary)_0%,transparent_60%)] opacity-[0.08]" />

      <header className="relative flex items-center justify-between gap-3 px-4 py-4 sm:px-6">
        <BrandMark compactOnPhone={true} />
        <SiteControls />
      </header>

      <main className="relative flex flex-1 items-center justify-center px-6 pb-24">
        <StatusBody
          {...body}
          action={
            action ?? (
              <Button type="button" variant="outline" size="lg" className="mt-8" icon={<ArrowLeft className="size-4 rtl:-scale-x-100" />} onClick={() => router.back()}>
                {t('common.back') || 'Back'}
              </Button>
            )
          }
        />
      </main>
    </div>
  )
}
