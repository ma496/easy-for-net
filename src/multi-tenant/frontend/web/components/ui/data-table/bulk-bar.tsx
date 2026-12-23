'use client'

import type { ReactNode } from 'react'
import { Menu, MenuButton, MenuItem, MenuItems } from '@headlessui/react'
import type { RowData } from '@tanstack/react-table'
import { ChevronDown, X } from 'lucide-react'
import { cn } from '@/lib/utils'
import { useTranslation } from '@/i18n'
import { Button } from '../button'
import { Tooltip } from '../tooltip'
import { DataTableSelectAll } from './checkbox-cell'
import { useDataTable } from './context'
import { rowActionItemVariants } from './row-actions'
import { BULK_BAR_ATTRIBUTE } from './selection-focus'

/** What a bulk action is handed besides the rows. */
export interface DataTableBulkActionHelpers {
  /**
   * Clears the selection and returns focus to the select-all checkbox. Call it once the request succeeded
   * and before opening a result dialog, so that closing the dialog lands on a control that still exists.
   */
  clearSelection: () => void
  /** Focuses the select-all checkbox. Pass it to `showBulkResult` as `onClose`. */
  focusSelectAll: () => void
  /** Focuses the bulk bar, which stays after a failed request. Pass it to `apiErrorAlert` as `onClose`. */
  focusBar: () => void
}

/** One action of the bulk bar, applied to the selected rows. */
export interface DataTableBulkAction<TData extends RowData> {
  label: string
  icon: ReactNode
  onClick: (rows: TData[], helpers: DataTableBulkActionHelpers) => void
  variant?: 'default' | 'danger'
  /** Computed from the selected rows when a function, for an action that would change none of them. */
  disabled?: boolean | ((rows: TData[]) => boolean)
  /** Leaves the action out, so callers can list every action and gate each one inline. */
  hidden?: boolean
  /** The action's request is running: it shows a spinner and everything else in the bar is disabled. */
  isLoading?: boolean
}

/** Props for the DataTableBulkBar, the bar of actions over the selected rows. */
interface DataTableBulkBarProps<TData extends RowData> {
  /** `table` lies over the header row while rows are selected; `cards` is a permanent select-all row that becomes the bar. */
  layout: 'table' | 'cards'
  actions: DataTableBulkAction<TData>[]
  helpers: DataTableBulkActionHelpers
}

/**
 * DataTableBulkBar shows how many rows are selected, a button clearing them and the table's bulk actions,
 * which fold into one menu when the bar is narrow. Neither layout moves the rows when it appears.
 */
export function DataTableBulkBar<TData extends RowData>({ layout, actions, helpers }: DataTableBulkBarProps<TData>) {
  const { selectedRows } = useDataTable<TData>()
  const { t } = useTranslation()

  const active = selectedRows.length > 0
  const groupProps = active ? { [BULK_BAR_ATTRIBUTE]: '', role: 'group', tabIndex: -1, 'aria-label': t('table.selection.bulkActions') || 'Bulk actions' } : {}
  const focusClass = 'focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-hidden'
  const content = active && <BulkBarContent<TData> actions={actions} helpers={helpers} />

  if (layout === 'cards') {
    return (
      <div
        {...groupProps}
        className={cn('@container sticky top-14 z-20 mb-3 flex h-11 items-center gap-2 rounded-lg border bg-surface px-4', focusClass, active ? 'border-primary/40 shadow-md' : 'border-border')}
      >
        <DataTableSelectAll showLabel={!active} />
        {content}
      </div>
    )
  }

  if (!active) return null

  return (
    <div className="sticky top-14 z-20 h-0">
      <div {...groupProps} className={cn('@container absolute inset-s-12 inset-e-0 top-0 flex h-10 items-center gap-2 rounded-e-lg border border-primary/40 bg-surface px-3 shadow-md', focusClass)}>
        {content}
      </div>
    </div>
  )
}

/** The count, the clear button and the actions, the same in both layouts. */
function BulkBarContent<TData extends RowData>({ actions, helpers }: Pick<DataTableBulkBarProps<TData>, 'actions' | 'helpers'>) {
  const { selectedRows, selectionDisabled } = useDataTable<TData>()
  const { t } = useTranslation()

  const count = selectedRows.length
  const visible = actions.filter((action) => !action.hidden)
  const isRunning = visible.some((action) => action.isLoading)
  const isBusy = selectionDisabled || isRunning
  const isDisabled = ({ disabled }: DataTableBulkAction<TData>) => isBusy || (typeof disabled === 'function' ? disabled(selectedRows) : Boolean(disabled))
  const run = (action: DataTableBulkAction<TData>) => action.onClick(selectedRows, helpers)
  const clearLabel = t('table.selection.clear') || 'Clear selection'

  return (
    <>
      <span className="text-sm font-medium whitespace-nowrap text-foreground tabular-nums">{t('table.selection.count', { count }) || `Selected: ${count}`}</span>
      <Tooltip content={clearLabel}>
        <button type="button" className="icon-btn size-8 cursor-pointer focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-hidden" aria-label={clearLabel} disabled={isBusy} onClick={helpers.clearSelection}>
          <X className="h-4 w-4" />
        </button>
      </Tooltip>

      {visible.length > 0 && (
        <>
          <div className="ms-auto hidden items-center gap-2 @3xl:flex">
            {visible.map((action) => (
              <Button
                key={action.label}
                type="button"
                size="sm"
                variant={action.variant === 'danger' ? 'outline-danger' : 'outline'}
                className="whitespace-nowrap"
                icon={action.icon}
                isLoading={action.isLoading}
                disabled={isDisabled(action)}
                onClick={() => run(action)}
              >
                {action.label}
              </Button>
            ))}
          </div>

          <div className="ms-auto @3xl:hidden">
            <Menu>
              <MenuButton as={Button} type="button" size="sm" variant="outline" className="whitespace-nowrap" isLoading={isRunning} disabled={isBusy}>
                {t('table.actions') || 'Actions'}
                <ChevronDown />
              </MenuButton>
              {/* The anchor is logical: `end` is already the left edge in a right-to-left page. */}
              <MenuItems anchor="bottom end" modal={false} className="menu-surface z-50 min-w-44 [--anchor-gap:2px] focus:outline-none">
                {visible.map((action) => (
                  <MenuItem key={action.label} disabled={isDisabled(action)}>
                    <button type="button" className={rowActionItemVariants({ variant: action.variant })} onClick={() => run(action)}>
                      {action.icon}
                      <span>{action.label}</span>
                    </button>
                  </MenuItem>
                ))}
              </MenuItems>
            </Menu>
          </div>
        </>
      )}
    </>
  )
}
