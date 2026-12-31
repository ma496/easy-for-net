'use client'

import { memo, useCallback, useRef, useState } from 'react'
import { createParser } from 'nuqs'
import { Eye, History, RotateCw, UserSearch, X } from 'lucide-react'
import { useTranslation } from '@/i18n'
import { useFilterDraft, useListScreen, useTableUrlState } from '@/hooks'
import { ApiErrorMessages, Badge, Button } from '@/components/ui'
import { DataTable, DataTableExportButton, DataTableFilterButton, DataTablePagination, DataTableProvider, DataTableRowActions, DataTableToolbar, createDataTableColumnHelper } from '@/components/ui/data-table'
import { warningAlert, type ExportFormat } from '@/lib/utils'
import { useAppSelector } from '@/store/hooks'
import { SortDirection } from '@/store/api'
import { useAuditLogListQuery, useLazyAuditLogListQuery, type AuditLogListDto, type AuditLogListRequest } from '@/store/api/audit'
import { AuditLogEntryModal } from './audit-log-entry-modal'
import { isExportCapped, toExportRow } from './audit-log-export'
import { AuditLogFilterPanel } from './audit-log-filter-panel'
import { auditKinds, auditLogHref, dayRangeToUtc, readAction, readActorId, readDay, readEntityId, readEntityType, type AuditLogFilters } from './audit-log-filters'
import { actionText, actionVariant, actorText, detailsText, recordKindText, recordText } from './audit-log-text'

/** The one column the API sorts by. */
const DATE_COLUMN = 'createdAt'

/** A filter kept in the URL. A value `read` refuses counts as no filter, rather than as a request the API refuses. */
const urlFilter = <T extends string>(read: (text: string) => T | null) => createParser<T>({ parse: read, serialize: String }).withOptions({ clearOnDefault: true, history: 'push' })

/** The list's query, asked again on every visit: no mutation invalidates the log, although most of them add to it. */
const useCurrentAuditLogListQuery = (request: AuditLogListRequest) => useAuditLogListQuery(request, { refetchOnMountOrArgChange: true })

const filterParsers = {
  from: urlFilter(readDay),
  to: urlFilter(readDay),
  action: urlFilter(readAction),
  entityType: urlFilter(readEntityType),
  entityId: urlFilter(readEntityId),
  actorId: urlFilter(readActorId),
}

/** The acting scope's audit log, and the entry opened from it. */
export const AuditLogTable = () => {
  const [entry, setEntry] = useState<AuditLogListDto | null>(null)
  const [isOpen, setIsOpen] = useState(false)

  const handleView = useCallback((viewed: AuditLogListDto) => {
    setEntry(viewed)
    setIsOpen(true)
  }, [])

  return (
    <>
      <AuditLogList onView={handleView} />
      <AuditLogEntryModal entry={entry} isOpen={isOpen} onClose={() => setIsOpen(false)} />
    </>
  )
}

/** Props for the AuditLogList. */
interface AuditLogListProps {
  onView: (entry: AuditLogListDto) => void
}

/**
 * The searchable, filterable list of entries with its export. Memoized so that opening an entry does not render
 * it again: a render recreates the cells, and the button the dialog returns focus to would be gone.
 */
const AuditLogList = memo(function AuditLogList({ onView }: AuditLogListProps) {
  const { t, i18n } = useTranslation()
  const url = useTableUrlState({ filters: filterParsers })
  const activeTenant = useAppSelector((state) => state.auth.activeTenant)

  const { action, entityType, entityId, actorId } = url.filters
  const applied: AuditLogFilters = {
    from: url.filters.from ?? '',
    to: url.filters.to ?? '',
    action: action ?? '',
    entityType: entityType ?? '',
    entityId: entityId ?? '',
  }
  // The range counts once, and only with its first day, without which it filters nothing.
  const activeFiltersCount = [applied.from, action, entityType, entityId, actorId].filter(Boolean).length

  const filters = useFilterDraft({
    url,
    applied,
    apply: (draft) =>
      url.filters.setMany({
        from: readDay(draft.from),
        to: readDay(draft.to || draft.from),
        action: readAction(draft.action),
        entityType: readEntityType(draft.entityType),
        entityId: readEntityId(draft.entityId),
      }),
  })

  const list = useListScreen({
    url,
    useQuery: useCurrentAuditLogListQuery,
    useLazyQuery: useLazyAuditLogListQuery,
    args: (request) => {
      // Every entry is exported newest first whatever the table's sort, or the cap would keep the oldest ones.
      // Unsorted is newest first too. A sort is always sent with its direction, since the API takes none as ascending.
      const isSorted = request.all || request.sortField === DATE_COLUMN
      return {
        ...request,
        sortField: isSorted ? DATE_COLUMN : undefined,
        sortDirection: request.all ? SortDirection.Desc : isSorted ? request.sortDirection : undefined,
        ...dayRangeToUtc(url.filters.from, url.filters.to),
        action: action ?? undefined,
        entityType: entityType ?? undefined,
        entityId: entityId ?? undefined,
        actorId: actorId ?? undefined,
      }
    },
    export: { name: 'audit-log', title: t('page.auditLog.title') || 'Audit log', row: (entry) => toExportRow(t, entry) },
  })
  const entries = list.table.data

  // Removing a chip removes the button that had the focus.
  const filterButtonRef = useRef<HTMLButtonElement>(null)
  const removeFilter = (cleared: { entityType: null; entityId: null } | { actorId: null }) => {
    void url.filters.setMany(cleared)
    url.resetPage()
    filterButtonRef.current?.focus()
  }

  const handleExport = async (format: ExportFormat, all: boolean) => {
    const exported = await list.exportButton.onExport(format, all)
    if (!all || !exported || !isExportCapped(exported)) return

    const count = new Intl.NumberFormat(i18n.language)
    const [total, limit] = [count.format(exported.total), count.format(exported.items.length)]
    await warningAlert({
      titleText: t('page.auditLog.export.cappedTitle') || 'Not every entry was exported',
      text: t('page.auditLog.export.capped', { total, limit }) || `${total} entries match. Only the newest ${limit} were exported. Narrow the filters to export the rest.`,
    })
  }

  // A chip names what it filters by from a loaded entry, and by its id until one has loaded.
  const filteredRecord = entityId && entries.find((entry) => entry.entityId === entityId && (!entityType || entry.entityType === entityType))
  const recordName = filteredRecord ? recordText(t, filteredRecord) : entityId
  const actorName = entries.find((entry) => entry.actorId === actorId)?.actorName ?? actorId

  const dateFormat = new Intl.DateTimeFormat(i18n.language, { dateStyle: 'medium', timeStyle: 'short' })
  const columnHelper = createDataTableColumnHelper<AuditLogListDto>()
  const columns = columnHelper.columns([
    columnHelper.accessor(DATE_COLUMN, {
      header: t('table.columns.date') || 'Date',
      cell: (info) => <span className="whitespace-nowrap text-muted-foreground tabular-nums">{dateFormat.format(new Date(info.getValue()))}</span>,
    }),
    columnHelper.accessor('action', {
      meta: { card: 'badge' },
      header: t('page.auditLog.columns.action') || 'Action',
      cell: (info) => <Badge variant={actionVariant(info.getValue())}>{actionText(t, info.getValue())}</Badge>,
      enableSorting: false,
    }),
    columnHelper.display({
      id: 'record',
      meta: { card: 'title' },
      header: t('page.auditLog.columns.record') || 'Record',
      cell: ({ row: { original } }) => {
        const name = recordText(t, original)
        const kind = recordKindText(t, original)
        return (
          <div className="min-w-0">
            <button
              type="button"
              title={name}
              aria-haspopup="dialog"
              aria-label={`${actionText(t, original.action)}, ${name}`}
              className="block max-w-full cursor-pointer rounded-sm text-start font-medium wrap-anywhere text-foreground hover:text-primary hover:underline focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-hidden lg:flex lg:max-w-64"
              onClick={() => onView(original)}
            >
              {/* The button keeps the page's direction, so a name in another script stays at the column's start. */}
              <bdi className="lg:truncate">{name}</bdi>
            </button>
            {kind && <span className="mt-0.5 block text-xs font-normal text-muted-foreground">{kind}</span>}
          </div>
        )
      },
    }),
    columnHelper.display({
      id: 'actor',
      header: t('page.auditLog.columns.actor') || 'Done by',
      cell: ({ row: { original } }) => {
        const actor = actorText(t, original)
        return (
          <bdi className={actor.isPerson ? 'wrap-anywhere text-muted-foreground' : 'text-subtle-foreground'}>
            {actor.text}
          </bdi>
        )
      },
    }),
    columnHelper.display({
      id: 'details',
      meta: { card: 'wide' },
      header: t('page.auditLog.columns.details') || 'Details',
      cell: ({ row: { original } }) => <span className="text-muted-foreground">{detailsText(t, original) || <>&mdash;</>}</span>,
    }),
    columnHelper.display({
      id: 'actions',
      header: t('table.actions') || 'Actions',
      cell: ({ row: { original } }) => (
        <DataTableRowActions
          actions={[
            {
              label: t('page.auditLog.view') || 'View details',
              icon: <Eye className="h-4 w-4" />,
              onClick: () => onView(original),
            },
            {
              label: t('page.auditLog.sameRecord') || 'Everything about this record',
              icon: <History className="h-4 w-4" />,
              href: auditLogHref({ entityType: original.entityType ?? '', entityId: original.entityId ?? '' }),
              hidden: !original.entityType || !original.entityId,
            },
            {
              label: t('page.auditLog.sameActor') || 'Everything by this person',
              icon: <UserSearch className="h-4 w-4" />,
              href: auditLogHref({ actorId: original.actorId ?? '' }),
              hidden: !original.actorId,
            },
          ]}
        />
      ),
    }),
  ])

  return (
    <DataTableProvider
      {...list.table}
      columns={columns}
      getRowId={(row) => row.id}
    >
      <p className="mb-4 text-sm text-muted-foreground">
        {activeTenant
          ? t('page.auditLog.scope.tenant', { tenant: activeTenant.name }) || `Changes and sign-ins in ${activeTenant.name}.`
          : t('page.auditLog.scope.platform') || "This is the platform's log. What is done inside a tenant is in that tenant's own log."}
      </p>

      <DataTableToolbar>
        <DataTableFilterButton {...filters.button} ref={filterButtonRef} activeFiltersCount={activeFiltersCount} />
        <DataTableExportButton {...list.exportButton} onExport={handleExport} />
      </DataTableToolbar>

      {filters.isOpen && (
        <AuditLogFilterPanel
          {...filters.panel}
          kinds={auditKinds(!!activeTenant)}
          canClear={activeFiltersCount > 0 || Object.values(filters.panel.filters).some(Boolean)}
        />
      )}

      {(entityId || actorId) && (
        <div className="mb-4 flex flex-wrap gap-2">
          {entityId && (
            <FilterChip
              text={t('page.auditLog.filter.recordChip', { name: recordName ?? '' }) || `Record: ${recordName}`}
              onRemove={() => removeFilter({ entityType: null, entityId: null })}
            />
          )}
          {actorId && (
            <FilterChip
              text={t('page.auditLog.filter.actorChip', { name: actorName ?? '' }) || `Done by: ${actorName}`}
              onRemove={() => removeFilter({ actorId: null })}
            />
          )}
        </div>
      )}

      {/* Only the list gives way to an error: the filters stay, as one of them may be what the API refused. */}
      {list.error ? (
        <div className="space-y-4 py-6">
          <ApiErrorMessages error={list.error} />
          <Button type="button" variant="secondary" onClick={() => void list.refetch()} isLoading={list.isFetching} icon={<RotateCw className="h-4 w-4" />}>
            {t('common.retry') || 'Retry'}
          </Button>
        </div>
      ) : (
        <>
          <DataTable
            cardsBelow="lg"
            emptyMessage={
              list.data?.total
                ? undefined
                : activeFiltersCount > 0 || url.search
                  ? t('page.auditLog.noMatch') || 'No entries match your search and filters'
                  : t('page.auditLog.empty') || 'Nothing has been recorded yet'
            }
          />
          <DataTablePagination siblingCount={1} />
        </>
      )}
    </DataTableProvider>
  )
})

/** A filter the panel does not name well, a record or a person, with a button that clears it. */
const FilterChip = ({ text, onRemove }: { text: string; onRemove: () => void }) => {
  const { t } = useTranslation()

  return (
    <Badge variant="secondary" type="outline" className="max-w-full">
      <span dir="auto" className="truncate" title={text}>
        {text}
      </span>
      <button
        type="button"
        aria-label={t('common.removeItem', { name: text }) || `Remove ${text}`}
        className="-me-1 inline-flex size-5 shrink-0 cursor-pointer items-center justify-center rounded-full hover:bg-secondary/10 focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-hidden"
        onClick={onRemove}
      >
        <X aria-hidden="true" className="size-3.5" />
      </button>
    </Badge>
  )
}
