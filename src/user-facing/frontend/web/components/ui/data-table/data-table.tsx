import { flexRender, type RowData } from '@tanstack/react-table'
import { useDataTable } from './context'
import { DataTableSortIcon } from './sort-icon'
import { Loader } from '..'
import { useTranslation } from '@/i18n'
import ScrollBar from 'react-perfect-scrollbar'
import { useEffect, useRef, useState, type ReactNode } from 'react'
import { flushSync } from 'react-dom'
import { DataTableCardList } from './card-list'
import { DataTableCardSort } from './card-sort'
import { DataTableEmpty } from './empty-state'
import { DataTableBulkBar, type DataTableBulkAction, type DataTableBulkActionHelpers } from './bulk-bar'
import { focusBulkBar, focusSelectAll, ownsFocus, SELECTION_ROOT_ATTRIBUTE } from './selection-focus'

/** Below which breakpoint rows render as cards rather than a table; `false` keeps the table at every width. */
export type DataTableCardsBelow = 'sm' | 'md' | 'lg' | false

// Spelled out in full so Tailwind sees every class it has to generate.
const responsiveClasses: Record<'sm' | 'md' | 'lg', { table: string; cards: string }> = {
  sm: { table: 'hidden sm:block', cards: 'sm:hidden' },
  md: { table: 'hidden md:block', cards: 'md:hidden' },
  lg: { table: 'hidden lg:block', cards: 'lg:hidden' },
}

/** Props for the DataTable, the body component that renders the table's header/rows from the shared DataTable context, with optional scrollbar suppression. */
interface DataTableProps<TData extends RowData> {
  className?: string
  suppressScrollX?: boolean
  suppressScrollY?: boolean
  /** Shown instead of the default "no records" message when there are no rows to render. */
  emptyMessage?: string
  /** Below this breakpoint each row renders as a card (placed by `meta.card` on its columns). Defaults to `md`. */
  cardsBelow?: DataTableCardsBelow
  /** What the bulk bar offers for the selected rows, when the provider has `enableRowSelection`. */
  bulkActions?: DataTableBulkAction<TData>[]
}

/**
 * DataTable is the body component of the data-table system that renders the table's headers (with click-to-sort affordance), rows, and either a loading indicator, a localized "no records" message (or a caller-supplied `emptyMessage`), or the data rows themselves from the shared DataTable context.
 * With `enableRowSelection` on the provider it adds the bulk bar carrying `bulkActions`.
 * Below `cardsBelow` it renders the same rows as a card list with a sort control instead, so a phone never scrolls a record sideways.
 */
export function DataTable<TData extends RowData>({ bulkActions, ...props }: DataTableProps<TData>) {
  const { enableRowSelection } = useDataTable<TData>()
  return enableRowSelection ? <SelectableDataTable<TData> bulkActions={bulkActions} {...props} /> : <DataTableLayouts<TData> {...props} />
}

/** DataTable with row selection on: both layouts with their bulk bars, the announcements, and where focus goes when the selection clears. */
function SelectableDataTable<TData extends RowData>({ bulkActions = [], ...props }: DataTableProps<TData>) {
  const { selectedRows, selectableIds, resetSelection } = useDataTable<TData>()
  const { t } = useTranslation()
  const rootRef = useRef<HTMLDivElement>(null)

  const count = selectedRows.length
  // Nothing is announced until a first selection was made.
  const [hasSelected, setHasSelected] = useState(false)
  if (count > 0 && !hasSelected) setHasSelected(true)

  const clearSelection = () => {
    const root = rootRef.current
    const moveFocus = root !== null && ownsFocus(root)
    // Flushed so the select-all checkbox is enabled, and the bar gone, before focus moves.
    flushSync(resetSelection)
    if (moveFocus) focusSelectAll(root)
  }
  const helpers: DataTableBulkActionHelpers = {
    clearSelection,
    focusSelectAll: () => {
      if (rootRef.current) focusSelectAll(rootRef.current)
    },
    focusBar: () => {
      if (rootRef.current) focusBulkBar(rootRef.current)
    },
  }

  // A page emptied by an action disables the select-all checkbox that focus was just given.
  const nothingSelectable = selectableIds.length === 0
  useEffect(() => {
    const root = rootRef.current
    const active = document.activeElement
    if (nothingSelectable && root && active instanceof HTMLInputElement && active.disabled && root.contains(active)) focusSelectAll(root)
  }, [nothingSelectable])

  return (
    <div ref={rootRef} {...{ [SELECTION_ROOT_ATTRIBUTE]: '' }} tabIndex={-1} className="relative rounded-lg focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-hidden">
      <p className="sr-only" aria-live="polite">
        {count > 0 ? t('table.selection.count', { count }) || `Selected: ${count}` : hasSelected ? t('table.selection.cleared') || 'Selection cleared' : ''}
      </p>
      <DataTableLayouts<TData>
        {...props}
        tableBar={<DataTableBulkBar<TData> layout="table" actions={bulkActions} helpers={helpers} />}
        cardsBar={<DataTableBulkBar<TData> layout="cards" actions={bulkActions} helpers={helpers} />}
      />
    </div>
  )
}

/** Props for DataTableLayouts: DataTable's own, and the bulk bar of each layout when selection is on. */
interface DataTableLayoutsProps<TData extends RowData> extends Omit<DataTableProps<TData>, 'bulkActions'> {
  tableBar?: ReactNode
  cardsBar?: ReactNode
}

/** The table, and below `cardsBelow` the card list in its place. */
function DataTableLayouts<TData extends RowData>({ cardsBelow = 'md', emptyMessage, tableBar, cardsBar, ...gridProps }: DataTableLayoutsProps<TData>) {
  if (!cardsBelow) {
    return (
      <>
        {tableBar}
        <DataTableGrid<TData> emptyMessage={emptyMessage} {...gridProps} />
      </>
    )
  }

  const classes = responsiveClasses[cardsBelow]
  return (
    <>
      <div className={classes.table}>
        {tableBar}
        <DataTableGrid<TData> emptyMessage={emptyMessage} {...gridProps} />
      </div>
      <div className={classes.cards}>
        <DataTableCardSort<TData> />
        {cardsBar}
        <DataTableCardList<TData> emptyMessage={emptyMessage} />
      </div>
    </>
  )
}

/** The table rendering of DataTable: at every width when cards are off, above `cardsBelow` otherwise. */
function DataTableGrid<TData extends RowData>({ className = '', suppressScrollX = false, suppressScrollY = true, emptyMessage }: Omit<DataTableProps<TData>, 'cardsBelow' | 'bulkActions'>) {
  const { columns, table, isFetching, enableRowSelection, rowSelection } = useDataTable<TData>()
  const { t } = useTranslation()
  const scrollBarRef = useRef<ScrollBar>(null)
  const containerRef = useRef<HTMLElement | null>(null)

  // perfect-scrollbar measures only when it mounts or re-renders, so a window resize, a sidebar toggle or a table
  // shown from display:none would leave its rails sized for the old width. Re-measure whenever the container or the
  // table changes size, so the horizontal rail appears on hover exactly when the table is wider than its space.
  useEffect(() => {
    const container = containerRef.current
    if (!container || typeof ResizeObserver === 'undefined') return
    const observer = new ResizeObserver(() => scrollBarRef.current?.updateScroll())
    observer.observe(container)
    if (container.firstElementChild) observer.observe(container.firstElementChild)
    return () => observer.disconnect()
  }, [])

  return (
    <ScrollBar
      ref={scrollBarRef}
      containerRef={(element) => {
        containerRef.current = element
      }}
      options={{
        suppressScrollX,
        suppressScrollY,
        // A full-width table can measure a fraction of a pixel wider than its container; that is not overflow.
        scrollXMarginOffset: 1,
        scrollYMarginOffset: 1,
      }}
    >
      <div className="relative">
        <table className={`w-full table-auto ${className}`}>
          <thead>
            {table.getHeaderGroups().map((headerGroup) => (
              <tr key={headerGroup.id}>
                {headerGroup.headers.map((header) => (
                  <th
                    key={header.id}
                    className="h-10 bg-surface-2 px-4 text-start text-xs font-medium tracking-wide whitespace-nowrap text-muted-foreground uppercase first:rounded-s-lg last:rounded-e-lg"
                    style={{ width: header.getSize(), minWidth: header.column.columnDef.minSize, maxWidth: header.column.columnDef.maxSize }}
                  >
                    {header.isPlaceholder ? null : (
                      <div className={`group flex items-center gap-1 ${header.column.getCanSort() ? 'cursor-pointer select-none hover:text-foreground' : ''}`} onClick={header.column.getToggleSortingHandler()}>
                        {flexRender(header.column.columnDef.header, header.getContext())}
                        {header.column.getCanSort() && <DataTableSortIcon isSorted={header.column.getIsSorted()} />}
                      </div>
                    )}
                  </th>
                ))}
              </tr>
            ))}
          </thead>
          <tbody className={isFetching ? 'pointer-events-none opacity-60 transition-opacity duration-150' : 'transition-opacity duration-150'} aria-busy={isFetching}>
            {/* The spinner stands in only for a first load; a refetch keeps the current rows, dimmed, so the table does not jump. */}
            {isFetching && table.getRowModel().rows.length === 0 ? (
              <tr>
                <td colSpan={columns.length} className="py-14 text-center">
                  <Loader size="lg" />
                </td>
              </tr>
            ) : table.getRowModel().rows.length > 0 ? (
              table.getRowModel().rows.map((row) => (
                <tr
                  key={row.id}
                  aria-selected={enableRowSelection ? Boolean(rowSelection[row.id]) : undefined}
                  className={`border-b border-border transition-colors last:border-b-0 hover:bg-surface-2/60 ${rowSelection[row.id] ? 'bg-primary/5' : ''}`}
                >
                  {row.getVisibleCells().map((cell) => (
                    <td
                      key={cell.id}
                      className="px-4 py-3 text-foreground"
                      style={{ width: cell.column.getSize(), minWidth: cell.column.columnDef.minSize, maxWidth: cell.column.columnDef.maxSize }}
                    >
                      {flexRender(cell.column.columnDef.cell, cell.getContext())}
                    </td>
                  ))}
                </tr>
              ))
            ) : (
              <tr>
                <td colSpan={columns.length}>
                  <DataTableEmpty message={emptyMessage ?? (t('table.noRecords') || 'No records found')} />
                </td>
              </tr>
            )}
          </tbody>
        </table>
      </div>
    </ScrollBar>
  )
}
