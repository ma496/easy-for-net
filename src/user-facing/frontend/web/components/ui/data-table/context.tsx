import React, { createContext, useCallback, useContext, useEffect, useState, ReactNode, useMemo } from 'react'
import { useTable, type ColumnVisibilityState, type PaginationState, type ReactTable, type RowData, type RowSelectionState, type SortingState } from '@tanstack/react-table'
import { dataTableFeatures, type DataTableColumnDef, type DataTableFeatures } from './features'
import { createSelectColumn } from './select-column'
import { pageAfterEmpty, pruneSelection, selectableRowIds, selectionViewKey } from './selection'

/** Sets the page. `replace` corrects the current history entry instead of adding one, for a move the user did not make. */
export type SetPagination = (updater: React.SetStateAction<PaginationState>, options?: { replace?: boolean }) => void

/** Shape of the data-table context shared by DataTableProvider, exposing the data, columns, sort/pagination/filter/selection state, and the underlying tanstack-react-table instance. */
interface DataTableContextProps<TData extends RowData> {
  data: TData[]
  rowCount?: number
  columns: DataTableColumnDef<TData>[]
  sorting: SortingState
  setSorting: React.Dispatch<React.SetStateAction<SortingState>>
  pagination: PaginationState
  setPagination: SetPagination
  globalFilter: string
  setGlobalFilter: React.Dispatch<React.SetStateAction<string>>
  columnVisibility: ColumnVisibilityState
  setColumnVisibility: React.Dispatch<React.SetStateAction<ColumnVisibilityState>>
  pageSizeOptions: number[]
  rowSelection: RowSelectionState
  setRowSelection: React.Dispatch<React.SetStateAction<RowSelectionState>>
  enableRowSelection: boolean
  /** The selected rows, in the order they are shown. */
  selectedRows: TData[]
  /** Ids of the rows on this page that may be selected; empty when selection is off. */
  selectableIds: string[]
  /** A bulk request is running, so the selection may not change. */
  selectionDisabled: boolean
  getRowLabel?: (row: TData) => string
  getSelectBlockedReason?: (row: TData) => string | undefined
  /** Empties the selection and lets the checkboxes work again at once, without waiting for `selectionDisabled` to drop. */
  resetSelection: () => void
  table: ReactTable<DataTableFeatures, TData>
  isFetching?: boolean
}

// The provider is generic over the row type and a context cannot be, so the value is held untyped and useDataTable names the row type back.
const DataTableContext = createContext<unknown>(undefined)

/**
 * useDataTable is the context hook for accessing the shared DataTable state and the underlying tanstack-react-table instance, throwing if used outside a DataTableProvider.
 */
export function useDataTable<TData extends RowData>() {
  const context = useContext(DataTableContext)
  if (context === undefined) {
    throw new Error('useDataTable must be used within a DataTableProvider')
  }
  return context as DataTableContextProps<TData>
}

/** Props for the DataTableProvider, which owns the parent-controlled state (sorting, pagination, global filter) and wires it into a tanstack-react-table instance configured for manual (server-side) operations. */
interface DataTableProviderProps<TData extends RowData> {
  children: ReactNode
  data: TData[]
  /** Rows in the whole list. Undefined when not known, as after a query error: a zero would read as a list just emptied, and move the page. */
  rowCount?: number
  columns: DataTableColumnDef<TData>[]
  pageSizeOptions?: number[]
  /** Adds the checkbox column and the bulk bar (`bulkActions` on DataTable). Pass `getRowId`, `getRowLabel` and `selectionScope` with it. */
  enableRowSelection?: boolean
  /** Keys rows by record id rather than position, so a selection follows the record when the list changes. */
  getRowId?: (row: TData) => string
  /** What the row's checkbox is called: "Select <label>". */
  getRowLabel?: (row: TData) => string
  /** Why a row cannot be selected, already translated; undefined when it can. */
  getSelectBlockedReason?: (row: TData) => string | undefined
  /** The applied search and filters, serialised (not the text still being typed); a change clears the selection. */
  selectionScope?: string
  /** Set while a bulk request runs, to freeze the selection. */
  selectionDisabled?: boolean
  sorting: SortingState
  setSorting: React.Dispatch<React.SetStateAction<SortingState>>
  pagination: PaginationState
  setPagination: SetPagination
  globalFilter: string
  setGlobalFilter: React.Dispatch<React.SetStateAction<string>>
  isFetching?: boolean
}

/**
 * DataTableProvider is a context provider that holds a tanstack-react-table instance configured for manual (server-side) sorting and pagination, plus column visibility and row selection state, exposing them to descendant data-table subcomponents.
 * It moves the list to the last page there is when the current one no longer exists.
 * With `enableRowSelection` it also owns the rules of the selection: it covers the current page only, clears when the page, page size, sort or `selectionScope` changes, and drops rows that left the list.
 * The search text is the caller's (`globalFilter`), filtered by the server, so the table registers no filtering feature and the toolbar reads and writes it through this context.
 */
export function DataTableProvider<TData extends RowData>({
  children,
  data,
  rowCount,
  columns: dataColumns,
  pageSizeOptions = [10, 20, 30, 50, 100],
  enableRowSelection = false,
  getRowId,
  getRowLabel,
  getSelectBlockedReason,
  selectionScope,
  selectionDisabled = false,
  sorting,
  setSorting,
  pagination,
  setPagination,
  globalFilter,
  setGlobalFilter,
  isFetching,
}: DataTableProviderProps<TData>) {
  const [columnVisibility, setColumnVisibility] = useState<ColumnVisibilityState>({})
  const [rowSelection, setRowSelection] = useState<RowSelectionState>({})
  // A finished action resets the selection before the caller's request flag has reached this component; until it does,
  // `released` keeps the stale flag from holding the checkboxes disabled.
  const [released, setReleased] = useState(false)
  if (released && !selectionDisabled) setReleased(false)
  const resetSelection = useCallback(() => {
    setRowSelection({})
    setReleased(true)
  }, [])

  // Created once: a new header or cell function is a new component to React, which would remount every checkbox and drop its focus.
  const selectColumn = useMemo(() => createSelectColumn<TData>(), [])
  const columns = useMemo(() => (enableRowSelection ? [selectColumn, ...dataColumns] : dataColumns), [enableRowSelection, selectColumn, dataColumns])
  const rowId = (row: TData, index: number) => getRowId?.(row) ?? String(index)
  const selectableIds = enableRowSelection ? selectableRowIds(data, rowId, getSelectBlockedReason) : []

  // Both adjustments are made while rendering, so no frame shows or acts on a selection that no longer holds.
  const viewKey = selectionViewKey({ pagination, sorting, scope: selectionScope })
  const [selectionView, setSelectionView] = useState(viewKey)
  if (viewKey !== selectionView) {
    setSelectionView(viewKey)
    setRowSelection({})
  } else {
    const kept = pruneSelection(rowSelection, selectableIds)
    if (kept !== rowSelection) setRowSelection(kept)
  }
  const selectedRows = data.filter((row, index) => rowSelection[rowId(row, index)])

  // Deleting every row of the last page, or an address naming a page past it, leaves the list on a page that does not exist.
  const existingPage = isFetching ? undefined : pageAfterEmpty(data.length, rowCount, pagination)
  useEffect(() => {
    if (existingPage !== undefined) setPagination((current) => ({ ...current, pageIndex: existingPage }), { replace: true })
  }, [existingPage, setPagination])

  const table = useTable({
    features: dataTableFeatures,
    data,
    columns,
    rowCount,
    state: {
      sorting,
      pagination,
      columnVisibility,
      rowSelection,
    },
    enableRowSelection: enableRowSelection && getSelectBlockedReason ? (row) => getSelectBlockedReason(row.original) === undefined : enableRowSelection,
    getRowId,
    onSortingChange: setSorting,
    onPaginationChange: setPagination,
    onColumnVisibilityChange: setColumnVisibility,
    onRowSelectionChange: setRowSelection,
    manualSorting: true,
    manualPagination: true,
  })

  // Not memoized: the table instance is new on every render, and each consumer reads it.
  const value: DataTableContextProps<TData> = {
    data,
    rowCount,
    columns,
    sorting,
    setSorting,
    pagination,
    setPagination,
    globalFilter,
    setGlobalFilter,
    columnVisibility,
    setColumnVisibility,
    pageSizeOptions,
    rowSelection,
    setRowSelection,
    enableRowSelection,
    selectedRows,
    selectableIds,
    selectionDisabled: selectionDisabled && !released,
    getRowLabel,
    getSelectBlockedReason,
    resetSelection,
    table,
    isFetching,
  }

  return <DataTableContext.Provider value={value}>{children}</DataTableContext.Provider>
}
