import type { RowData } from '@tanstack/react-table'
import { SELECT_COLUMN_ID } from './card-layout'
import { DataTableCheckboxCell, DataTableSelectAll } from './checkbox-cell'
import { createDataTableColumnHelper, type DataTableColumnDef } from './features'

const SELECT_COLUMN_SIZE = 48

/** The checkbox column DataTableProvider puts first when row selection is on. */
export function createSelectColumn<TData extends RowData>(): DataTableColumnDef<TData> {
  return createDataTableColumnHelper<TData>().display({
    id: SELECT_COLUMN_ID,
    size: SELECT_COLUMN_SIZE,
    minSize: SELECT_COLUMN_SIZE,
    maxSize: SELECT_COLUMN_SIZE,
    header: () => <DataTableSelectAll />,
    cell: ({ row }) => <DataTableCheckboxCell row={row} />,
  })
}
