import { getServerTranslation } from '@/i18n'
import { AuditLogTable } from './_components/audit-log-table'
import { PageContent } from '@/components/layouts'

/** Props for the audit log page, providing the localized route lang segment. */
interface AuditLogPageProps {
  params: Promise<{ lang: string }>
}

/** Server-rendered audit log page that resolves the localized title and description and renders the log. */
const AuditLogPage = async ({ params }: AuditLogPageProps) => {
  const { lang } = await params
  const title = (await getServerTranslation(lang, 'page.auditLog.title')) || 'Audit log'
  const description = (await getServerTranslation(lang, 'page.auditLog.description')) || 'Who changed what, and every sign-in.'

  return (
    <PageContent title={title} description={description}>
      <AuditLogTable />
    </PageContent>
  )
}

export default AuditLogPage
