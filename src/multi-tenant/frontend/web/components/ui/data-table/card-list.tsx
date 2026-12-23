import { flexRender, type Cell, type Header, type RowData } from '@tanstack/react-table'
import { useDataTable } from './context'
import { resolveCardLayout } from './card-layout'
import { DataTableEmpty } from './empty-state'
import { Loader } from '..'
import { useTranslation } from '@/i18n'
import { cn } from '@/lib/utils'
import type { DataTableFeatures } from './features'

/** Props for DataTableCardList, the small-screen rendering of a data table's rows. */
interface DataTableCardListProps {
  className?: string
  emptyMessage?: string
}

/**
 * DataTableCardList renders each row of the shared DataTable context as a card rather than a table
 * row, so a phone reads a record top to bottom instead of scrolling it sideways. Cells keep the
 * renderers their columns declare; `meta.card` decides where each one sits (see `resolveCardLayout`),
 * and the column header becomes the field's label.
 */
export function DataTableCardList<TData extends RowData>({ className = '', emptyMessage }: DataTableCardListProps) {
  const { table, isFetching, rowSelection } = useDataTable<TData>()
  const { t } = useTranslation()

  const columns = table.getVisibleLeafColumns()
  const layout = resolveCardLayout(columns.map((column) => ({ id: column.id, placement: column.columnDef.meta?.card })))
  const headers = new Map<string, Header<DataTableFeatures, TData, unknown>>(table.getFlatHeaders().map((header) => [header.column.id, header]))

  const label = (columnId: string) => {
    const header = headers.get(columnId)
    return header && !header.isPlaceholder ? flexRender(header.column.columnDef.header, header.getContext()) : null
  }

  const rows = table.getRowModel().rows
  // The spinner stands in only for a first load; a refetch keeps the current cards, dimmed, so the list does not jump.
  if (isFetching && rows.length === 0) {
    return (
      <div className="py-12 text-center text-muted-foreground">
        <Loader size="lg" />
      </div>
    )
  }

  if (rows.length === 0) {
    return <DataTableEmpty message={emptyMessage ?? (t('table.noRecords') || 'No records found')} />
  }

  return (
    <ul className={cn('space-y-3 transition-opacity duration-150', isFetching && 'pointer-events-none opacity-60', className)} aria-busy={isFetching}>
      {rows.map((row) => {
        const cells = new Map<string, Cell<DataTableFeatures, TData, unknown>>(row.getVisibleCells().map((cell) => [cell.column.id, cell]))
        const render = (columnId?: string) => {
          const cell = columnId ? cells.get(columnId) : undefined
          return cell ? flexRender(cell.column.columnDef.cell, cell.getContext()) : null
        }
        // A labelled field with nothing under it reads as broken, so an empty value shows a dash.
        const field = (columnId: string) => {
          const cell = cells.get(columnId)
          const value = cell?.column.accessorFn ? cell.getValue() : undefined
          const empty = cell?.column.accessorFn !== undefined && (value == null || value === '' || (Array.isArray(value) && value.length === 0))
          return empty ? <span className="text-subtle-foreground">&mdash;</span> : render(columnId)
        }
        const hasBody = layout.fields.length > 0 || layout.wide.length > 0

        return (
          <li
            key={row.id}
            className={cn(
              'rounded-xl border border-border p-4 shadow-xs',
              rowSelection[row.id] ? 'border-primary/40 bg-primary/10' : 'bg-surface',
            )}
          >
            <div className="flex items-start gap-3">
              {layout.select && <div className="pt-0.5">{render(layout.select)}</div>}
              <div className="min-w-0 flex-1">
                {layout.title && <div className="font-semibold wrap-break-word text-foreground">{render(layout.title)}</div>}
                {layout.subtitles.map((id) => (
                  <div key={id} className="mt-0.5 text-xs wrap-break-word text-muted-foreground">
                    {render(id)}
                  </div>
                ))}
              </div>
              {(layout.badges.length > 0 || layout.actions) && (
                <div className="flex shrink-0 items-start gap-2">
                  {layout.badges.length > 0 && (
                    <div className="flex flex-col items-end gap-1.5">
                      {layout.badges.map((id) => (
                        <span key={id}>{render(id)}</span>
                      ))}
                    </div>
                  )}
                  {layout.actions && render(layout.actions)}
                </div>
              )}
            </div>

            {hasBody && (
              // One row per field, label at the start and value at the end, so every value lines up
              // whatever the field count; a wide field puts its label above a full-width value.
              <dl className="mt-3 divide-y divide-border border-t border-border text-sm">
                {layout.fields.map((id) => (
                  <div key={id} className="flex items-center justify-between gap-4 py-2.5 last:pb-0">
                    <dt className="shrink-0 text-muted-foreground">{label(id)}</dt>
                    <dd className="flex min-w-0 justify-end text-end wrap-break-word">{field(id)}</dd>
                  </div>
                ))}
                {layout.wide.map((id) => (
                  <div key={id} className="py-2.5 last:pb-0">
                    <dt className="text-muted-foreground">{label(id)}</dt>
                    <dd className="mt-1 wrap-break-word">{field(id)}</dd>
                  </div>
                ))}
              </dl>
            )}
          </li>
        )
      })}
    </ul>
  )
}
