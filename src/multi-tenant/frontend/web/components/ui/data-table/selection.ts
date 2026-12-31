import type { PaginationState, RowSelectionState, SortingState } from '@tanstack/react-table'

/** What the rows on screen depend on; a selection belongs to one such view and clears when it changes. */
export interface SelectionView {
  pagination: PaginationState
  sorting: SortingState
  /** The caller's applied search and filters, serialised. */
  scope?: string
}

/** One string per view, equal exactly when the page, page size, sort, applied search and filters are. */
export function selectionViewKey({ pagination, sorting, scope }: SelectionView): string {
  return JSON.stringify([pagination.pageIndex, pagination.pageSize, sorting.map(({ id, desc }) => [id, desc]), scope ?? ''])
}

/** The ids of the rows that may be selected: those `getBlockedReason` gives no reason against. */
export function selectableRowIds<TData>(rows: TData[], getRowId: (row: TData, index: number) => string, getBlockedReason?: (row: TData) => string | undefined): string[] {
  return rows.flatMap((row, index) => (getBlockedReason?.(row) === undefined ? [getRowId(row, index)] : []))
}

/**
 * Drops from a selection the rows that left the list or can no longer be selected. Returns the same object
 * when nothing was dropped, so it is safe to compare while rendering.
 */
export function pruneSelection(selection: RowSelectionState, selectableIds: string[]): RowSelectionState {
  const selected = Object.keys(selection)
  const selectable = new Set(selectableIds)
  const kept = selected.filter((id) => selection[id] && selectable.has(id))
  return kept.length === selected.length ? selection : selectAll(kept)
}

/** A selection of exactly these rows. */
export function selectAll(ids: string[]): RowSelectionState {
  return Object.fromEntries(ids.map((id) => [id, true]))
}

/** How the select-all checkbox shows a selection: checked when every selectable row is in it, indeterminate when only some are. */
export function selectAllState(selection: RowSelectionState, selectableIds: string[]): { checked: boolean; indeterminate: boolean } {
  const count = selectableIds.filter((id) => selection[id]).length
  const checked = count > 0 && count === selectableIds.length
  return { checked, indeterminate: count > 0 && !checked }
}

/** The page to go to when the current one came back empty (its last rows were deleted), or undefined when it exists, is the first, or the count is not known. */
export function pageAfterEmpty(rowsOnPage: number, rowCount: number | undefined, { pageIndex, pageSize }: PaginationState): number | undefined {
  if (rowCount === undefined || rowsOnPage > 0 || pageIndex <= 0) return undefined
  const last = Math.max(Math.ceil(rowCount / pageSize) - 1, 0)
  return last < pageIndex ? last : undefined
}
