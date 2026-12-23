'use client'

import { useEffect, useId, useLayoutEffect, useRef, useTransition } from 'react'
import { usePathname } from 'next/navigation'
import { Home, RefreshCw, TriangleAlert } from 'lucide-react'
import { useTranslation, withLocale, withoutLocale } from '@/i18n'
import { Button } from '@/components/ui'
import { getErrorDigest, holdDocumentTitle } from '@/lib/utils'
import { StatusBody } from './status-body'
import { StatusScreen } from './status-screen'

/** What Next.js hands an `error.tsx`, as far as the error screens use it. */
export interface RouteErrorProps {
  /** Whatever was thrown; not necessarily an `Error`. */
  error: unknown
  /** Refetches the failed segment from the server and renders it again. */
  retry: () => void
}

/** Props for the {@link ErrorScreen} component. */
interface ErrorScreenProps extends RouteErrorProps {
  /** `content` inside a shell that is still on screen; `page` where nothing is, so the screen brings its own top bar and `<main>`. */
  frame: 'page' | 'content'
  /** Where the second button leads, without a locale. */
  homeHref?: string
  /** The second button's text, already translated; "Go to home page" when omitted. */
  homeLabel?: string
}

/**
 * What an `error.tsx` shows in place of a page that failed: "Try again", a way home, and the reference that
 * finds the error in the server's logs. It never shows the error's own message, name or stack, which may hold
 * anything; React has already logged them.
 */
export const ErrorScreen = ({ error, retry, frame, homeHref = '/', homeLabel }: ErrorScreenProps) => {
  const { t, i18n } = useTranslation()
  const pathname = usePathname()
  const [isPending, startTransition] = useTransition()
  const titleRef = useRef<HTMLHeadingElement>(null)
  const messageId = useId()

  const title = t('error.page.title') || 'Something went wrong'
  const brandName = t('brand.name') || 'Easy For Net'
  const digest = getErrorDigest(error)

  // The page that held focus is gone. The title is read with the message, and again when a retry fails.
  useEffect(() => {
    titleRef.current?.focus()
  }, [error])

  // The tab still names the page that failed. A layout effect, so the title is given back in the same commit
  // that removes the screen.
  useLayoutEffect(() => holdDocumentTitle(`${title} | ${brandName}`), [title, brandName])

  const action = (
    <>
      <div className="mt-8 flex flex-col gap-2 sm:flex-row sm:justify-center">
        <Button type="button" size="lg" icon={<RefreshCw className="size-4" />} isLoading={isPending} onClick={() => startTransition(() => retry())}>
          {t('error.page.retry') || 'Try again'}
        </Button>
        {withoutLocale(pathname) !== homeHref && (
          // A plain link, so the page loads afresh: the error boundary clears by itself only when the path
          // changes, which a visit that is redirected straight back here would not do.
          <a href={withLocale(homeHref, i18n.language)} className="btn btn-secondary btn-lg">
            <Home className="size-4" aria-hidden="true" />
            {homeLabel ?? (t('page.auth.tenantNotFound.homeAction') || 'Go to home page')}
          </a>
        )}
      </div>
      <p role="status" className="sr-only">
        {isPending ? t('common.loading') || 'Loading...' : ''}
      </p>
      {digest && (
        <p className="mt-8 text-xs text-muted-foreground">
          {t('error.page.reference') || 'If this keeps happening, send this reference to support:'}
          <bdi dir="ltr" className="mt-1 block font-mono break-all text-foreground select-all">
            {digest}
          </bdi>
        </p>
      )}
    </>
  )

  const body = { icon: TriangleAlert, title, message: t('error.page.message') || 'This page could not be shown. Trying again may fix it.', action, titleRef, messageId }

  if (frame === 'page') return <StatusScreen {...body} />

  return (
    <div className="flex min-h-[50vh] items-center justify-center py-12">
      <StatusBody {...body} animate={false} />
    </div>
  )
}
