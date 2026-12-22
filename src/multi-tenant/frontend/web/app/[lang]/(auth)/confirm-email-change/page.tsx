import { getServerTranslation } from '@/i18n'
import { ConfirmEmailChangeView } from './_components/confirm-email-change-view'
import { AuthShell } from '../_components/auth-shell'
import { Metadata } from 'next'

export async function generateMetadata({ params }: { params: Promise<{ lang: string }> }): Promise<Metadata> {
  const { lang } = await params
  return {
    title: (await getServerTranslation(lang, 'page.confirmEmailChange.title')) || 'Confirm Email Change',
  }
}

/**
 * Server-routed wrapper for the page the change-of-email link opens, framing ConfirmEmailChangeView with the split auth layout.
 * Anonymous (`anonymousUrls`), and opened signed in just as well: the link may land in any browser.
 */
const BoxedConfirmEmailChange = async () => {
  return (
    <AuthShell>
      <ConfirmEmailChangeView />
    </AuthShell>
  )
}

export default BoxedConfirmEmailChange
