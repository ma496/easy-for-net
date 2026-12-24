import { format } from 'date-fns'
import type { AuditLogListDto, AuditLogListResponse } from '@/store/api/audit'
import { actionText, actorText, changesText, kindText, reasonText, recordText, type Translate } from './audit-log-text'

/**
 * The export's rows, keyed by translated header. `exportData` is what keeps a value that begins like a
 * formula from becoming one in a spreadsheet.
 */
export const toExportRows = (t: Translate, entries: AuditLogListDto[]): Record<string, string>[] =>
  entries.map((entry) => ({
    [t('table.columns.date') || 'Date']: format(new Date(entry.createdAt), 'yyyy-MM-dd HH:mm:ss xxx'),
    [t('page.auditLog.columns.action') || 'Action']: actionText(t, entry.action),
    [t('page.auditLog.columns.kind') || 'Kind of record']: entry.entityType ? kindText(t, entry.entityType) : '',
    [t('page.auditLog.columns.record') || 'Record']: recordText(t, entry),
    [t('page.auditLog.columns.recordId') || 'Record ID']: entry.entityId ?? '',
    [t('page.auditLog.columns.actor') || 'Done by']: actorText(t, entry).text,
    [t('page.auditLog.columns.reason') || 'Reason']: entry.changes?.reason ? reasonText(t, entry.changes.reason) : '',
    [t('page.auditLog.columns.changes') || 'Changes']: changesText(t, entry),
    [t('page.auditLog.columns.ipAddress') || 'IP address']: entry.ipAddress ?? '',
    [t('page.auditLog.columns.browser') || 'Browser']: entry.userAgent ?? '',
  }))

/** Whether the API stopped an export of every entry at its cap, so that some matching entries are missing. */
export const isExportCapped = ({ items, total }: AuditLogListResponse): boolean => total > items.length
