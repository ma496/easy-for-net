'use client'

import { useTranslation } from '@/i18n'
import { Button } from '@/components/ui'
import { DatePicker, Input, Select } from '@/components/ui/form'
import { Search, X } from 'lucide-react'
import { ENTITY_ID_MAX_LENGTH, auditActions, formatDay, parseDay, type AuditLogFilters } from './audit-log-filters'
import { actionText, kindText } from './audit-log-text'

/** Props for the AuditLogFilterPanel: the draft filters, what they may be, and the search and clear callbacks. */
interface AuditLogFilterPanelProps {
  filters: AuditLogFilters
  /** The kinds of record the acting scope's log can hold. */
  kinds: string[]
  /** Whether there is anything to clear, a filter the panel has no field for included. */
  canClear: boolean
  onChange: (filters: AuditLogFilters) => void
  onSearch: () => void
  onClear: () => void
}

const labelClassName = 'mb-1.5 block text-xs font-medium text-muted-foreground'

/** Filter panel of the audit log: a range of days, an action, a kind of record and a record's id. */
export const AuditLogFilterPanel = ({ filters, kinds, canClear, onChange, onSearch, onClear }: AuditLogFilterPanelProps) => {
  const { t } = useTranslation()

  // A link may name a kind the list does not offer, which must still show as the one applied.
  const offeredKinds = filters.entityType && !kinds.includes(filters.entityType) ? [...kinds, filters.entityType] : kinds
  const from = parseDay(filters.from)

  return (
    <form
      className="mb-4 panel-2"
      onSubmit={(event) => {
        event.preventDefault()
        onSearch()
      }}
    >
      <div className="grid grid-cols-1 gap-4 sm:grid-cols-2 xl:grid-cols-[minmax(0,1.35fr)_minmax(0,1fr)_minmax(0,1fr)_minmax(0,1.1fr)]">
        <div className="min-w-0">
          <label htmlFor="auditLogDates" className={labelClassName}>
            {t('page.auditLog.filter.dates') || 'Dates'}
          </label>
          <DatePicker
            mode="range"
            name="dates"
            id="auditLogDates"
            selected={from && { from, to: parseDay(filters.to) }}
            onSelect={(range) => onChange({ ...filters, from: formatDay(range?.from), to: formatDay(range?.to) })}
            placeholder={t('page.auditLog.filter.anyDate') || 'Any date'}
          />
        </div>

        <div className="min-w-0">
          <label htmlFor="auditLogAction" className={labelClassName}>
            {t('page.auditLog.columns.action') || 'Action'}
          </label>
          <Select
            name="action"
            id="auditLogAction"
            options={auditActions.map((action) => ({ label: actionText(t, action), value: action }))}
            value={filters.action}
            onChange={(_, value) => onChange({ ...filters, action: value })}
            placeholder={t('table.filter.all') || 'All'}
          />
        </div>

        <div className="min-w-0">
          <label htmlFor="auditLogKind" className={labelClassName}>
            {t('page.auditLog.columns.kind') || 'Kind of record'}
          </label>
          <Select
            name="entityType"
            id="auditLogKind"
            options={offeredKinds.map((kind) => ({ label: kindText(t, kind), value: kind }))}
            value={filters.entityType}
            onChange={(_, value) => onChange({ ...filters, entityType: value })}
            placeholder={t('table.filter.all') || 'All'}
          />
        </div>

        <div className="min-w-0">
          <label htmlFor="auditLogRecordId" className={labelClassName}>
            {t('page.auditLog.columns.recordId') || 'Record ID'}
          </label>
          <Input
            name="entityId"
            id="auditLogRecordId"
            dir="ltr"
            maxLength={ENTITY_ID_MAX_LENGTH}
            value={filters.entityId}
            onChange={(event) => onChange({ ...filters, entityId: event.target.value })}
            placeholder={t('page.auditLog.filter.recordIdPlaceholder') || 'Paste a record ID'}
          />
        </div>
      </div>

      <div className="mt-4 flex justify-end gap-2">
        <Button type="button" variant="ghost" onClick={onClear} disabled={!canClear} icon={<X className="h-4 w-4" />}>
          {t('table.filter.clear') || 'Clear'}
        </Button>
        <Button type="submit" icon={<Search className="h-4 w-4" />}>
          {t('table.filter.search') || 'Search'}
        </Button>
      </div>
    </form>
  )
}
