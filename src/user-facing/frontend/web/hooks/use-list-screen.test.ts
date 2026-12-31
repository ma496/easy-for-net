import { configureStore } from '@reduxjs/toolkit'
import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { Provider } from 'react-redux'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { SortDirection } from '@/store/api'
import { appApi } from '@/store/api/_app-api'
import { useListScreen, type ListScreenRequest, type ListScreenUrl } from './use-list-screen'

const { apiErrorAlert, exportData } = vi.hoisted(() => ({ apiErrorAlert: vi.fn(), exportData: vi.fn() }))

vi.mock('@/lib/utils', () => ({ apiErrorAlert, exportData }))

interface Row {
  id: string
}

type Args = ListScreenRequest & { group?: string }

const list = (...ids: string[]) => ({ items: ids.map((id) => ({ id })), total: ids.length })

const urlState = (overrides: Partial<ListScreenUrl> = {}): ListScreenUrl => ({
  page: 2,
  pageSize: 20,
  search: '',
  sortField: null,
  sortDirection: null,
  pagination: { pageIndex: 1, pageSize: 20 },
  sorting: [],
  searchInput: '',
  setPagination: vi.fn(),
  setSorting: vi.fn(),
  setGlobalFilter: vi.fn(),
  ...overrides,
})

/** What the list query answers. */
interface Answer {
  data?: { items: Row[]; total: number }
  isFetching: boolean
  error?: { status: number; data: undefined }
}

const error = { status: 429, data: undefined }

/** Renders a screen that uses the hook, and hands back what the hook gave it and what it asked the API for. */
const render = ({ url = urlState(), answer = { data: list('a', 'b'), isFetching: false }, everyRow = {} }: { url?: ListScreenUrl; answer?: Answer; everyRow?: Partial<Omit<Answer, 'isFetching'>> } = {}) => {
  const useQuery = vi.fn((_args: Args) => ({ ...answer, refetch: () => undefined }))
  const fetchAll = vi.fn((_args: Args) => Object.assign(Promise.resolve(everyRow), { unsubscribe: () => undefined }))
  const useScreen = () =>
    useListScreen({
      url,
      useQuery,
      useLazyQuery: () => [fetchAll] as const,
      args: (request) => ({ ...request, group: 'sales' }),
      export: { name: 'rows', title: 'Zeilen', row: (row: Row) => ({ Kennung: row.id }) },
    })

  let screen: ReturnType<typeof useScreen> | undefined
  const Screen = () => {
    screen = useScreen()
    return null
  }
  renderToStaticMarkup(createElement(Screen))
  return { screen: screen!, asked: useQuery.mock.calls[0][0], fetchAll }
}

beforeEach(() => {
  apiErrorAlert.mockClear()
  exportData.mockClear()
})

describe('useListScreen, the request', () => {
  it('is the page the address names, with what the screen adds', () => {
    expect(render().asked).toEqual({ page: 2, pageSize: 20, sortField: undefined, sortDirection: SortDirection.Asc, search: undefined, group: 'sales' })
  })

  it('carries the applied search and the sort', () => {
    const url = urlState({ search: 'bob', searchInput: 'bobby', sortField: 'email', sortDirection: 'desc' })

    expect(render({ url }).asked).toMatchObject({ search: 'bob', sortField: 'email', sortDirection: SortDirection.Desc })
  })
})

describe('useListScreen, the table', () => {
  it('shows the rows and the state of the address, the search box as it is being typed', () => {
    const url = urlState({ search: 'bob', searchInput: 'bobby' })

    expect(render({ url }).screen.table).toEqual({
      data: [{ id: 'a' }, { id: 'b' }],
      rowCount: 2,
      isFetching: false,
      sorting: url.sorting,
      setSorting: url.setSorting,
      pagination: url.pagination,
      setPagination: url.setPagination,
      globalFilter: 'bobby',
      setGlobalFilter: url.setGlobalFilter,
    })
  })

  it('counts no rows while the first page loads, as the footer cannot read an unknown count', () => {
    expect(render({ answer: { isFetching: true } }).screen.table).toMatchObject({ data: [], rowCount: 0, isFetching: true })
  })

  it('does not know the count after an error, as a zero would move the list to another page', () => {
    expect(render({ answer: { isFetching: false, error } }).screen.table.rowCount).toBeUndefined()
    expect(render({ answer: { data: list(), isFetching: false, error } }).screen.table.rowCount).toBeUndefined()
  })
})

describe('useListScreen, the export', () => {
  it.each<[string, Answer, boolean]>([
    ['there are rows', { data: list('a'), isFetching: false }, false],
    ['the rows are loading', { data: list('a'), isFetching: true }, true],
    ['there are none', { data: list(), isFetching: false }, true],
    ['nothing has loaded', { isFetching: false }, true],
    ['the list failed to load', { data: list('a'), isFetching: false, error }, true],
  ])('when %s', (_when, answer, disabled) => {
    expect(render({ answer }).screen.exportButton).toMatchObject({ disabled, isExporting: false })
  })

  it('saves the rows of the page without asking for them again', async () => {
    const { screen, fetchAll } = render()

    expect(await screen.exportButton.onExport('csv', false)).toEqual(list('a', 'b'))
    expect(fetchAll).not.toHaveBeenCalled()
    expect(exportData).toHaveBeenCalledExactlyOnceWith('csv', [{ Kennung: 'a' }, { Kennung: 'b' }], 'Zeilen', 'rows')
  })

  it('asks for every row with the arguments of the list, and saves the answer', async () => {
    const { screen, asked, fetchAll } = render({ url: urlState({ search: 'bob', sortField: 'email', sortDirection: 'desc' }), everyRow: { data: list('a', 'b', 'c') } })

    expect(await screen.exportButton.onExport('excel', true)).toEqual(list('a', 'b', 'c'))
    expect(fetchAll).toHaveBeenCalledExactlyOnceWith({ ...asked, all: true })
    expect(exportData).toHaveBeenCalledExactlyOnceWith('excel', [{ Kennung: 'a' }, { Kennung: 'b' }, { Kennung: 'c' }], 'Zeilen', 'rows')
  })

  it('says why a refused export failed, and never saves the previous answer that comes with it', async () => {
    const { screen } = render({ everyRow: { data: list('old'), error } })

    expect(await screen.exportButton.onExport('csv', true)).toBeUndefined()
    expect(apiErrorAlert).toHaveBeenCalledExactlyOnceWith(error)
    expect(exportData).not.toHaveBeenCalled()
  })

  it('saves no file without rows', async () => {
    const { screen } = render({ everyRow: { data: list() } })

    expect(await screen.exportButton.onExport('csv', true)).toBeUndefined()
    expect(exportData).not.toHaveBeenCalled()
    expect(apiErrorAlert).not.toHaveBeenCalled()
  })
})

describe('useListScreen, an export once it is done', () => {
  it('is not asked for again when a change makes the list outdated, as each one counts towards the export limit', async () => {
    const asked = vi.fn()
    const api = appApi.enhanceEndpoints({ addTagTypes: ['Rows'] }).injectEndpoints({
      endpoints: (builder) => ({
        rowList: builder.query<{ items: Row[]; total: number }, ListScreenRequest>({
          queryFn: (request) => {
            asked(request)
            return { data: list('a') }
          },
          providesTags: ['Rows'],
        }),
      }),
    })
    const store = configureStore({ reducer: { [api.reducerPath]: api.reducer }, middleware: (getDefault) => getDefault().concat(api.middleware) })

    let onExport: ((format: 'csv', all: boolean) => Promise<unknown>) | undefined
    const Screen = () => {
      const { exportButton } = useListScreen({
        url: urlState(),
        useQuery: api.useRowListQuery,
        useLazyQuery: api.useLazyRowListQuery,
        args: (request) => request,
        export: { name: 'rows', title: 'Zeilen', row: (row: Row) => ({ Kennung: row.id }) },
      })
      onExport = exportButton.onExport
      return null
    }
    const App = () => Provider({ store, children: createElement(Screen) })
    renderToStaticMarkup(createElement(App))

    await onExport!('csv', true)
    expect(asked).toHaveBeenCalledTimes(1)
    expect(exportData).toHaveBeenCalledTimes(1)

    store.dispatch(api.util.invalidateTags(['Rows']))
    await new Promise((resolve) => setTimeout(resolve, 20))
    expect(asked).toHaveBeenCalledTimes(1)
  })
})
