'use client'

import { memo, useCallback, useEffect, useRef, useState } from 'react'
import { createParser } from 'nuqs'
import { Eye, History, RotateCw, UserSearch, X } from 'lucide-react'
import { useTranslation } from '@/i18n'
import { useTableUrlState } from '@/hooks'
import { ApiErrorMessages, Badge, Button } from '@/components/ui'
import { DataTable, DataTableExportButton, DataTableFilterButton, DataTablePagination, DataTableProvider, DataTableRowActions, DataTableToolbar, createDataTableColumnHelper, pageAfterEmpty } from '@/components/ui/data-table'
import { apiErrorAlert, exportData, warningAlert, type ExportFormat } from '@/lib/utils'
import { useAppSelector } from '@/store/hooks'
import { SortDirection } from '@/store/api'
import { useAuditLogListQuery, useLazyAuditLogListQuery, type AuditLogListDto } from '@/store/api/audit'
import { AuditLogEntryModal } from './audit-log-entry-modal'
import { isExportCapped, toExportRows } from './audit-log-export'
import { AuditLogFilterPanel } from './audit-log-filter-panel'
import { auditKinds, auditLogHref, dayRangeToUtc, emptyAuditLogFilters, readAction, readActorId, readDay, readEntityId, readEntityType, type AuditLogFilters } from './audit-log-filters'
import { actionText, actionVariant, actorText, detailsText, recordKindText, recordText } from './audit-log-text'

/** The one column the API sorts by. */
const DATE_COLUMN = 'createdAt'

/** A filter kept in the URL. A value `read` refuses counts as no filter, rather than as a request the API refuses. */
const urlFilter = <T extends string>(read: (text: string) => T | null) => createParser<T>({ parse: read, serialize: String }).withOptions({ clearOnDefault: true, history: 'push' })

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

  const [isExporting, setIsExporting] = useState(false)
  const [filtersOpen, setFiltersOpen] = useState(false)
  const [pendingFilters, setPendingFilters] = useState(applied)

  // While the panel is open, the draft follows the URL each time the applied filters change, opening included.
  const appliedKey = filtersOpen ? JSON.stringify(applied) : null
  const [syncedKey, setSyncedKey] = useState<string | null>(null)
  if (appliedKey !== syncedKey) {
    setSyncedKey(appliedKey)
    if (appliedKey !== null) setPendingFilters(applied)
  }

  const criteria = {
    search: url.search || undefined,
    ...dayRangeToUtc(url.filters.from, url.filters.to),
    action: action ?? undefined,
    entityType: entityType ?? undefined,
    entityId: entityId ?? undefined,
    actorId: actorId ?? undefined,
  }
  const isSorted = url.sortField === DATE_COLUMN

  const { data, isFetching, error, refetch } = useAuditLogListQuery(
    {
      ...criteria,
      page: url.page,
      pageSize: url.pageSize,
      // Unsorted is newest first. A sort is always sent with its direction, since the API takes none as ascending.
      sortField: isSorted ? DATE_COLUMN : undefined,
      sortDirection: isSorted ? (url.sortDirection === 'desc' ? SortDirection.Desc : SortDirection.Asc) : undefined,
    },
    // No mutation invalidates the log, although most of them add to it.
    { refetchOnMountOrArgChange: true },
  )
  const [fetchEntries] = useLazyAuditLogListQuery()
  const entries = data?.items ?? []

  // An address may name a page past the last, as when entries were deleted since: go to the last one there is.
  const { setPagination } = url
  const existingPage = data && !isFetching && !error ? pageAfterEmpty(data.items.length, data.total, url.pagination) : undefined
  useEffect(() => {
    if (existingPage !== undefined) setPagination((current) => ({ ...current, pageIndex: existingPage }), { replace: true })
  }, [existingPage, setPagination])

  // Removing a chip removes the button that had the focus.
  const filterButtonRef = useRef<HTMLButtonElement>(null)
  const removeFilter = (cleared: { entityType: null; entityId: null } | { actorId: null }) => {
    void url.filters.setMany(cleared)
    url.resetPage()
    filterButtonRef.current?.focus()
  }

  const handleSearch = () => {
    void url.filters.setMany({
      from: readDay(pendingFilters.from),
      to: readDay(pendingFilters.to || pendingFilters.from),
      action: readAction(pendingFilters.action),
      entityType: readEntityType(pendingFilters.entityType),
      entityId: readEntityId(pendingFilters.entityId),
    })
    url.resetPage()
    setFiltersOpen(false)
  }

  const handleClear = () => {
    setPendingFilters(emptyAuditLogFilters)
    url.filters.clearFilters()
    url.resetPage()
  }

  const handleExport = async (format: ExportFormat, all: boolean) => {
    setIsExporting(true)
    try {
      let exported = data
      if (all) {
        // Newest first whatever the table's sort, or the cap would keep the oldest entries.
        const response = await fetchEntries({ ...criteria, all: true, sortField: DATE_COLUMN, sortDirection: SortDirection.Desc })
        if (response.error) {
          apiErrorAlert(response.error)
          return
        }
        exported = response.data
      }
      if (!exported?.items.length) return

      exportData(format, toExportRows(t, exported.items), 'Audit log', 'audit-log')

      if (all && isExportCapped(exported)) {
        const count = new Intl.NumberFormat(i18n.language)
        const [total, limit] = [count.format(exported.total), count.format(exported.items.length)]
        await warningAlert({
          titleText: t('page.auditLog.export.cappedTitle') || 'Not every entry was exported',
          text: t('page.auditLog.export.capped', { total, limit }) || `${total} entries match. Only the newest ${limit} were exported. Narrow the filters to export the rest.`,
        })
      }
    } finally {
      setIsExporting(false)
    }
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
      data={entries}
      rowCount={data?.total ?? 0}
      columns={columns}
      getRowId={(row) => row.id}
      sorting={url.sorting}
      setSorting={url.setSorting}
      pagination={url.pagination}
      setPagination={url.setPagination}
      globalFilter={url.searchInput}
      setGlobalFilter={url.setGlobalFilter}
      isFetching={isFetching}
    >
      <p className="mb-4 text-sm text-muted-foreground">
        {activeTenant
          ? t('page.auditLog.scope.tenant', { tenant: activeTenant.name }) || `Changes and sign-ins in ${activeTenant.name}.`
          : t('page.auditLog.scope.platform') || "This is the platform's log. What is done inside a tenant is in that tenant's own log."}
      </p>

      <DataTableToolbar>
        <DataTableFilterButton ref={filterButtonRef} isOpen={filtersOpen} onToggle={() => setFiltersOpen(!filtersOpen)} activeFiltersCount={activeFiltersCount} />
        <DataTableExportButton onExport={handleExport} isExporting={isExporting} disabled={isFetching || !!error || !entries.length} />
      </DataTableToolbar>

      {filtersOpen && (
        <AuditLogFilterPanel
          filters={pendingFilters}
          kinds={auditKinds(!!activeTenant)}
          canClear={activeFiltersCount > 0 || Object.values(pendingFilters).some(Boolean)}
          onChange={setPendingFilters}
          onSearch={handleSearch}
          onClear={handleClear}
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
      {error ? (
        <div className="space-y-4 py-6">
          <ApiErrorMessages error={error} />
          <Button type="button" variant="secondary" onClick={() => void refetch()} isLoading={isFetching} icon={<RotateCw className="h-4 w-4" />}>
            {t('common.retry') || 'Retry'}
          </Button>
        </div>
      ) : (
        <>
          <DataTable
            cardsBelow="lg"
            emptyMessage={
              data?.total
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
