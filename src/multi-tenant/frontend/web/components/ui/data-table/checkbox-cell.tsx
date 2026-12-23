import { useId } from 'react'
import type { Row, RowData } from '@tanstack/react-table'
import { cn } from '@/lib/utils'
import { useTranslation } from '@/i18n'
import { Tooltip } from '../tooltip'
import { useDataTable } from './context'
import type { DataTableFeatures } from './features'
import { selectAll, selectAllState } from './selection'
import { focusBulkBar, SELECT_ALL_ATTRIBUTE } from './selection-focus'

/** Pads the checkbox to a 40px target without taking more room than the box itself. */
const checkboxTargetClass = '-m-3 flex items-center p-3'

/** Props for the DataTableCheckboxCell, a tanstack-table row-selection checkbox bound to a single table row. */
interface DataTableCheckboxCellProps<TData extends RowData> {
  row: Row<DataTableFeatures, TData>
}

/**
 * DataTableCheckboxCell renders a single row's selection checkbox, named after the row (`getRowLabel` on the provider).
 * A row the provider's `getSelectBlockedReason` refuses is disabled and says why, in a tooltip and to screen readers.
 * A selected row also offers a shortcut to the bulk bar, shown while the keyboard is in the cell.
 */
export function DataTableCheckboxCell<TData extends RowData>({ row }: DataTableCheckboxCellProps<TData>) {
  const { rowSelection, selectionDisabled, getRowLabel, getSelectBlockedReason } = useDataTable<TData>()
  const { t } = useTranslation()
  const reasonId = useId()

  const name = getRowLabel?.(row.original) ?? row.id
  const blockedReason = getSelectBlockedReason?.(row.original)
  const selected = Boolean(rowSelection[row.id])
  const disabled = selectionDisabled || blockedReason !== undefined

  const checkbox = (
    <label className={cn(checkboxTargetClass, disabled ? 'cursor-not-allowed' : 'cursor-pointer')}>
      <input
        type="checkbox"
        className="form-checkbox"
        aria-label={t('table.selection.selectRow', { name }) || `Select ${name}`}
        aria-describedby={blockedReason === undefined ? undefined : reasonId}
        checked={selected}
        disabled={disabled}
        onChange={(event) => row.toggleSelected(event.target.checked)}
      />
    </label>
  )

  return (
    <div className="group/select relative flex items-center">
      {blockedReason === undefined ? (
        checkbox
      ) : (
        <>
          <Tooltip content={blockedReason}>{checkbox}</Tooltip>
          <span id={reasonId} className="sr-only">
            {blockedReason}
          </span>
        </>
      )}
      {/* Hidden by opacity rather than display, so that Tab can move from the checkbox to it. */}
      {selected && (
        <button
          type="button"
          className="absolute inset-s-full top-1/2 z-10 pointer-events-none ms-2 inline-flex -translate-y-1/2 cursor-pointer items-center rounded-md border border-border bg-surface px-2 py-1 text-xs font-medium whitespace-nowrap text-foreground opacity-0 shadow-md group-has-focus-visible/select:pointer-events-auto group-has-focus-visible/select:opacity-100 focus:pointer-events-auto focus:opacity-100 focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-hidden"
          onClick={(event) => focusBulkBar(event.currentTarget)}
        >
          {t('table.selection.goToActions') || 'Go to bulk actions'}
        </button>
      )}
    </div>
  )
}

/** Props for the DataTableCheckboxHeader, a "select all" checkbox in the data-table header that supports an indeterminate state. */
interface DataTableCheckboxHeaderProps {
  checked: boolean
  indeterminate: boolean
  disabled?: boolean
  /** The checkbox's accessible name. */
  label: string
  /** Shows the label beside the checkbox as well. */
  showLabel?: boolean
  onChange: (checked: boolean) => void
}

/**
 * DataTableCheckboxHeader renders the header "select-all" checkbox for a data table, exposing a controlled checked/indeterminate state for partial-selection scenarios.
 */
export function DataTableCheckboxHeader({ checked, indeterminate, disabled = false, label, showLabel = false, onChange }: DataTableCheckboxHeaderProps) {
  return (
    <div className="flex items-center">
      <label className={cn(checkboxTargetClass, 'gap-2', disabled ? 'cursor-not-allowed' : 'cursor-pointer')}>
        <input
          {...{ [SELECT_ALL_ATTRIBUTE]: '' }}
          type="checkbox"
          className="form-checkbox"
          aria-label={label}
          checked={checked}
          disabled={disabled}
          ref={(el) => {
            if (el) {
              el.indeterminate = indeterminate
            }
          }}
          onChange={(event) => onChange(event.target.checked)}
        />
        {showLabel && <span className="text-sm text-foreground">{label}</span>}
      </label>
    </div>
  )
}

/** DataTableSelectAll is the DataTableCheckboxHeader bound to the shared DataTable context: it selects or clears every selectable row on the page. */
export function DataTableSelectAll({ showLabel }: { showLabel?: boolean }) {
  const { rowSelection, setRowSelection, selectableIds, selectionDisabled } = useDataTable()
  const { t } = useTranslation()

  return (
    <DataTableCheckboxHeader
      {...selectAllState(rowSelection, selectableIds)}
      disabled={selectionDisabled || selectableIds.length === 0}
      label={t('table.selection.selectAll') || 'Select all on this page'}
      showLabel={showLabel}
      onChange={(checked) => setRowSelection(checked ? selectAll(selectableIds) : {})}
    />
  )
}
