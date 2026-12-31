'use client'

import { useState } from 'react'
import { SortDirection, type ListDto } from '@/store/api'
import { apiErrorAlert, exportData, type ApiError, type ExportFormat } from '@/lib/utils'
import type { useTableUrlState } from './use-table-url-state'

/** The part of `useTableUrlState` a list screen reads. */
export type ListScreenUrl = Pick<
  ReturnType<typeof useTableUrlState>,
  'page' | 'pageSize' | 'search' | 'sortField' | 'sortDirection' | 'pagination' | 'setPagination' | 'sorting' | 'setSorting' | 'searchInput' | 'setGlobalFilter'
>

/** What the address asks a list for, before `args` turns it into the endpoint's own request. */
export interface ListScreenRequest {
  page: number
  pageSize: number
  sortField?: string
  sortDirection: SortDirection
  search?: string
  /** Set for an "all records" export, and never for the table. */
  all?: true
}

/** Options of {@link useListScreen}: where the rows come from. */
interface ListScreenOptions<TRow, TArgs> {
  url: ListScreenUrl
  /** The endpoint's query hook. */
  useQuery: (args: TArgs) => { data?: ListDto<TRow>; isFetching: boolean; error?: ApiError; refetch: () => unknown }
  /** Builds the endpoint's request, the applied filters included. An export of every record is asked for with it too. */
  args: (request: ListScreenRequest) => TArgs
}

/** The options a list with an export passes besides. */
interface ListScreenExportOptions<TRow, TArgs> {
  /** The endpoint's lazy query hook, which fetches every record. */
  useLazyQuery: () => readonly [(args: TArgs) => PromiseLike<{ data?: ListDto<TRow>; error?: ApiError }> & { unsubscribe: () => void }, ...unknown[]]
  export: {
    /** The file's name, without its extension. */
    name: string
    /** The sheet's name, translated. */
    title: string
    /** One row of the file, keyed by translated header. Name the row's type in it, as the query hooks do not give it away. */
    row: (row: TRow) => Record<string, unknown>
  }
}

/** What {@link useListScreen} answers. */
interface ListScreen<TRow> {
  /** The query's own answer, for what a screen shows besides the table. */
  data: ListDto<TRow> | undefined
  /** Why the list failed to load, to show with `ListError` in place of the table. */
  error: ApiError
  isFetching: boolean
  refetch: () => unknown
  /** What `DataTableProvider` takes from the list. */
  table: Pick<ListScreenUrl, 'sorting' | 'setSorting' | 'pagination' | 'setPagination' | 'setGlobalFilter'> & {
    data: TRow[]
    rowCount: number | undefined
    isFetching: boolean
    globalFilter: string
  }
}

/** What a list with an export gets besides. */
interface ListScreenWithExport<TRow> extends ListScreen<TRow> {
  /** The props of `DataTableExportButton`. */
  exportButton: {
    /** Saves the file, and answers the list it holds, or nothing when none was saved. */
    onExport: (format: ExportFormat, all: boolean) => Promise<ListDto<TRow> | undefined>
    isExporting: boolean
    disabled: boolean
  }
}

/** Stands in for the lazy query of a list without an export. */
const useNoLazyQuery = () => [() => Object.assign(Promise.resolve({}), { unsubscribe: () => {} })] as const

/**
 * Everything a list screen does the same way as the others: it turns the address into the request, fetches the
 * page, and exports it. The columns, the toolbar, the permissions and the row actions stay in the screen.
 *
 * @example
 *   const url = useTableUrlState()
 *   const list = useListScreen({
 *     url,
 *     useQuery: useRoleListQuery,
 *     useLazyQuery: useLazyRoleListQuery,
 *     args: (request) => request,
 *     export: { name: 'roles', title: t('page.roles.title') || 'Roles', row: (role: RoleListDto) => ({ [t('table.columns.name') || 'Name']: role.name }) },
 *   })
 */
export function useListScreen<TRow, TArgs>(options: ListScreenOptions<TRow, TArgs> & ListScreenExportOptions<TRow, TArgs>): ListScreenWithExport<TRow>
export function useListScreen<TRow, TArgs>(options: ListScreenOptions<TRow, TArgs>): ListScreen<TRow>
export function useListScreen<TRow, TArgs>({
  url,
  useQuery,
  useLazyQuery = useNoLazyQuery,
  args,
  export: exported,
}: ListScreenOptions<TRow, TArgs> & Partial<ListScreenExportOptions<TRow, TArgs>>): ListScreenWithExport<TRow> {
  const request: ListScreenRequest = {
    page: url.page,
    pageSize: url.pageSize,
    sortField: url.sortField ?? undefined,
    sortDirection: url.sortDirection === 'desc' ? SortDirection.Desc : SortDirection.Asc,
    search: url.search || undefined,
  }
  const { data, isFetching, error, refetch } = useQuery(args(request))
  const [fetchAll] = useLazyQuery()
  const [isExporting, setIsExporting] = useState(false)

  const onExport = async (format: ExportFormat, all: boolean) => {
    if (!exported) return undefined
    setIsExporting(true)
    try {
      let list = data
      if (all) {
        const fetching = fetchAll(args({ ...request, all: true }))
        const response = await fetching
        // Let go of the answer, or every later change to the list would ask for the whole export again.
        fetching.unsubscribe()
        // A refused request still carries the previous answer's data, which would save an old file.
        if (response.error) {
          apiErrorAlert(response.error)
          return undefined
        }
        list = response.data
      }
      if (!list?.items.length) return undefined

      exportData(format, list.items.map(exported.row), exported.title, exported.name)
      return list
    } finally {
      setIsExporting(false)
    }
  }

  return {
    data,
    error,
    isFetching,
    refetch,
    table: {
      data: data?.items ?? [],
      // Unknown after an error: a zero would read as a page just emptied, and move the list to another one.
      // Zero while loading, since the footer cannot read an unknown count.
      rowCount: error ? undefined : (data?.total ?? 0),
      isFetching,
      sorting: url.sorting,
      setSorting: url.setSorting,
      pagination: url.pagination,
      setPagination: url.setPagination,
      globalFilter: url.searchInput,
      setGlobalFilter: url.setGlobalFilter,
    },
    exportButton: { onExport, isExporting, disabled: isFetching || !!error || !data?.total },
  }
}
