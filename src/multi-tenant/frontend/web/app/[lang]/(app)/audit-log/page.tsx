import { getServerTranslation } from '@/i18n'
import { AuditLogTable } from './_components/audit-log-table'
import { PageContent } from '@/components/layouts'

/** Props for the audit log page, providing the localized route lang segment. */
interface AuditLogPageProps {
  params: Promise<{ lang: string }>
}

/** Server-rendered audit log page that resolves the localized title and renders the acting scope's log. */
const AuditLogPage = async ({ params }: AuditLogPageProps) => {
  const { lang } = await params
  const title = (await getServerTranslation(lang, 'page.auditLog.title')) || 'Audit log'

  return (
    <PageContent title={title}>
      <AuditLogTable />
    </PageContent>
  )
}

export default AuditLogPage
