import { describe, expect, it, vi } from 'vitest'
import type { ApiError } from '@/lib/utils'
import type { ListDto, ListRequestDto } from '@/store/api'
import { createOptionLoader, type OptionLoaderInputs } from './option-loader'

interface Item {
  id: string
  name: string
  closed?: boolean
}

interface Request extends ListRequestDto<string> {
  tenantId?: string
  tags?: { color?: string; size?: string }
}

const error = (status: number): ApiError => ({ status, data: undefined })

/** The items `from` to `to`: `{ id: '1', name: 'Item 1' }` and so on. */
const items = (from: number, to: number): Item[] => Array.from({ length: to - from + 1 }, (_, index) => ({ id: `${from + index}`, name: `Item ${from + index}` }))

/** Lets the loader handle the answers it was given. */
const settle = () => new Promise<void>((resolve) => setImmediate(resolve))

/** A loader on a fake API that keeps every request open until the test answers it. Pages hold two items. */
const setup = (overrides: Partial<OptionLoaderInputs<Item, Request>> = {}) => {
  const requests: Request[] = []
  const answers: ((answer: { data?: ListDto<Item>; error?: ApiError }) => void)[] = []
  const inputs: OptionLoaderInputs<Item, Request> = {
    fetch: (request) => {
      requests.push(request)
      return new Promise((resolve) => answers.push(resolve))
    },
    getLabel: (item) => item.name,
    getValue: (item) => item.id,
    isDisabled: (item) => !!item.closed,
    pageSize: 2,
    ...overrides,
  }
  const loader = createOptionLoader<Item, Request>()
  loader.update(inputs)

  return {
    loader,
    requests,
    /** Renders the field again, with what changed. */
    update: (changes: Partial<OptionLoaderInputs<Item, Request>> = {}) => loader.update(Object.assign(inputs, changes)),
    /** Answers the request at `index`, the first one being 0. */
    answer: (index: number, found: Item[], total = found.length) => {
      answers[index]({ data: { items: found, total } })
      return settle()
    },
    /** Fails the request at `index`. As RTK Query does, the answer still carries the data of an earlier one. */
    fail: (index: number, status = 500) => {
      answers[index]({ data: { items: items(90, 91), total: 2 }, error: error(status) })
      return settle()
    },
    shown: () => loader.getState().options.map((option) => option.value),
  }
}

describe('option loader, paging', () => {
  it('asks for the first page at once and shows its options', async () => {
    const { loader, requests, answer } = setup()

    expect(requests).toEqual([{ page: 1, pageSize: 2 }])
    expect(loader.getState()).toMatchObject({ options: [], loading: 'first' })

    await answer(0, [{ id: '1', name: 'Item 1' }, { id: '2', name: 'Item 2', closed: true }], 5)

    expect(loader.getState()).toMatchObject({
      options: [
        { value: '1', label: 'Item 1', disabled: false },
        { value: '2', label: 'Item 2', disabled: true },
      ],
      hasMore: true,
      loading: undefined,
    })
  })

  it('adds each next page until the pages cover the total, a list that fills its last page included', async () => {
    const { loader, requests, answer, shown } = setup()
    await answer(0, items(1, 2), 4)

    loader.loadMore()
    expect(loader.getState().loading).toBe('more')
    await answer(1, items(3, 4), 4)
    loader.loadMore()

    expect(shown()).toEqual(['1', '2', '3', '4'])
    expect(loader.getState().hasMore).toBe(false)
    expect(requests).toEqual([{ page: 1, pageSize: 2 }, { page: 2, pageSize: 2 }])
  })

  it('does not take a short page for the last one', async () => {
    const { loader, requests, answer } = setup()
    await answer(0, items(1, 1), 4)

    loader.loadMore()

    expect(requests).toHaveLength(2)
  })

  it('ends at an empty page, whatever the total says', async () => {
    const { loader, requests, answer } = setup()
    await answer(0, items(1, 2), 10)
    loader.loadMore()
    await answer(1, [], 10)

    loader.loadMore()

    expect(loader.getState().hasMore).toBe(false)
    expect(requests).toHaveLength(2)
  })

  it('asks for one page at a time', async () => {
    const { loader, requests, answer } = setup()
    loader.loadMore()
    expect(requests).toHaveLength(1)
    await answer(0, items(1, 2), 10)

    loader.loadMore()
    loader.loadMore()

    expect(requests).toHaveLength(2)
  })

  it('shows an option once when two pages hold it', async () => {
    const { loader, answer, shown } = setup()
    await answer(0, items(1, 2), 4)
    loader.loadMore()
    await answer(1, items(2, 3), 4)

    expect(shown()).toEqual(['1', '2', '3'])
  })

  it('tells its subscribers of a change until they leave', async () => {
    const { loader, answer } = setup()
    const listener = vi.fn()
    const unsubscribe = loader.subscribe(listener)
    await answer(0, items(1, 2), 4)
    expect(listener).toHaveBeenCalled()

    listener.mockClear()
    unsubscribe()
    loader.loadMore()

    expect(listener).not.toHaveBeenCalled()
  })
})

describe('option loader, search', () => {
  it('reaches every page of the matches after the unsearched list was scrolled to its end', async () => {
    const { loader, requests, answer, shown } = setup()
    await answer(0, items(1, 2), 2)

    loader.search('item')
    expect(loader.getState()).toMatchObject({ options: [], loading: 'first' })
    await answer(1, items(3, 4), 4)
    loader.loadMore()
    await answer(2, items(5, 6), 4)

    expect(shown()).toEqual(['3', '4', '5', '6'])
    expect(requests.slice(1)).toEqual([{ page: 1, pageSize: 2, search: 'item' }, { page: 2, pageSize: 2, search: 'item' }])
  })

  it('changes nothing for a space around the text', async () => {
    const { loader, requests, answer, shown } = setup()
    await answer(0, items(1, 2), 2)
    loader.search('  ')
    loader.search('item')
    await answer(1, items(3, 4), 4)

    loader.search('item ')

    expect(shown()).toEqual(['3', '4'])
    expect(loader.getState().loading).toBeUndefined()
    expect(requests).toHaveLength(2)
  })

  it('ignores the answer to a search that was replaced, whether it comes before or after the latest one', async () => {
    const { loader, answer, shown } = setup()
    loader.search('a')
    loader.search('ab')

    await answer(0, items(1, 2), 9)
    expect(loader.getState()).toMatchObject({ options: [], loading: 'first' })
    await answer(2, items(5, 6), 2)
    await answer(1, items(3, 4), 9)

    expect(shown()).toEqual(['5', '6'])
    expect(loader.getState()).toMatchObject({ hasMore: false, loading: undefined })
  })
})

describe('option loader, errors', () => {
  it('publishes a failed first page as an error, not as an empty list', async () => {
    const { loader, fail } = setup()
    await fail(0, 503)

    expect(loader.getState()).toMatchObject({ options: [], loading: undefined, error: error(503) })
  })

  it('keeps the loaded options when a later page fails, and scrolling does not ask again', async () => {
    const { loader, requests, answer, fail, shown } = setup()
    await answer(0, items(1, 2), 6)
    loader.loadMore()
    await fail(1)

    loader.loadMore()

    expect(shown()).toEqual(['1', '2'])
    expect(loader.getState()).toMatchObject({ loading: undefined, error: error(500) })
    expect(requests).toHaveLength(2)
  })

  it('retries the page that failed, so that none is skipped', async () => {
    const { loader, requests, answer, fail, shown } = setup()
    await answer(0, items(1, 2), 6)
    loader.loadMore()
    await fail(1)

    loader.retry()
    expect(loader.getState()).toMatchObject({ loading: 'more', error: undefined })
    await answer(2, items(3, 4), 6)
    loader.loadMore()
    await answer(3, items(5, 6), 6)

    expect(requests.map((request) => request.page)).toEqual([1, 2, 2, 3])
    expect(shown()).toEqual(['1', '2', '3', '4', '5', '6'])
  })

  it('has nothing to retry without an error', async () => {
    const { loader, requests, answer } = setup()
    loader.retry()
    await answer(0, items(1, 2), 6)
    loader.retry()

    expect(requests).toHaveLength(1)
  })

  it('shows the matches of an earlier search again after one that failed', async () => {
    const { loader, answer, fail, shown } = setup()
    await answer(0, items(1, 2), 2)
    loader.search('broken')
    await fail(1)

    loader.search('')
    expect(loader.getState()).toMatchObject({ loading: 'first', error: undefined })
    await answer(2, items(1, 2), 2)

    expect(shown()).toEqual(['1', '2'])
  })

  it('ignores the failure of a search that was replaced', async () => {
    const { loader, answer, fail } = setup()
    loader.search('a')
    await answer(1, items(1, 2), 2)
    await fail(0)

    expect(loader.getState().error).toBeUndefined()
  })
})

describe('option loader, filters', () => {
  it('sends the filters with every page', async () => {
    const { loader, requests, answer } = setup({ filters: { tenantId: 't1' } })
    await answer(0, items(1, 2), 4)
    loader.loadMore()

    expect(requests).toEqual([{ page: 1, pageSize: 2, tenantId: 't1' }, { page: 2, pageSize: 2, tenantId: 't1' }])
  })

  it('asks for nothing when they are equal in content', async () => {
    const { requests, answer, update, shown } = setup({ filters: { tenantId: 't1', tags: { color: 'red', size: 'big' } } })
    await answer(0, items(1, 2), 4)

    update({ filters: { tags: { size: 'big', color: 'red' }, tenantId: 't1' } })

    expect(requests).toHaveLength(1)
    expect(shown()).toEqual(['1', '2'])
  })

  it('takes no filters, empty ones and undefined ones for the same', () => {
    const { requests, update } = setup()
    update({ filters: {} })
    update({ filters: { tenantId: undefined } })

    expect(requests).toHaveLength(1)
  })

  it('starts from the first page with the same search when they change, and drops answers for the old ones', async () => {
    const { loader, requests, answer, update, shown } = setup({ filters: { tenantId: 't1' } })
    loader.search('item')
    await answer(1, items(1, 2), 6)
    loader.loadMore()

    update({ filters: { tenantId: 't2' } })
    expect(loader.getState()).toMatchObject({ options: [], loading: 'first' })
    await answer(2, items(3, 4), 6)
    await answer(3, items(7, 8), 2)

    expect(shown()).toEqual(['7', '8'])
    expect(requests[3]).toEqual({ page: 1, pageSize: 2, search: 'item', tenantId: 't2' })
  })

  it('refuses, by type, the fields the loader owns and the one that switches paging off', () => {
    const filters: OptionLoaderInputs<Item, Request>['filters'][] = [
      // @ts-expect-error the loader pages
      { page: 2 },
      // @ts-expect-error the loader pages
      { pageSize: 2 },
      // @ts-expect-error the loader searches
      { search: 'a' },
      // @ts-expect-error the loader looks up the preselected values
      { includeIds: ['1'] },
      // @ts-expect-error it would switch the loader's paging off
      { all: true },
    ]

    expect(filters).toHaveLength(5)
  })
})

describe('option loader, preselected values', () => {
  /** The requests that look up names. */
  const lookups = (requests: Request[]) => requests.filter((request) => request.includeIds)

  it('looks up, with the filters, the name of a value that is not on the first page', async () => {
    const { loader, requests, answer, shown } = setup({ selectedIds: ['9'], filters: { tenantId: 't1' } })

    expect(requests).toEqual([{ page: 1, pageSize: 2, tenantId: 't1' }, { page: 1, pageSize: 1, includeIds: ['9'], tenantId: 't1' }])
    await answer(0, items(1, 2), 20)
    await answer(1, items(9, 9))

    expect(loader.getState().labels.get('9')).toBe('Item 9')
    expect(shown()).toEqual(['1', '2'])
  })

  it('asks for a value that no longer exists only once', async () => {
    const { loader, requests, answer, update } = setup({ selectedIds: ['gone'] })
    await answer(1, [])
    await answer(0, items(1, 2), 4)

    update({ selectedIds: ['gone'] })
    loader.loadMore()
    loader.search('item')

    expect(lookups(requests)).toHaveLength(1)
    expect(loader.getState().error).toBeUndefined()
  })

  it('asks only for the values that were added when the selection changes', async () => {
    const { requests, answer, update } = setup({ selectedIds: ['8'] })
    await answer(0, items(1, 2), 20)
    await answer(1, items(8, 8))

    update({ selectedIds: ['1', '8', '9'] })

    expect(lookups(requests).map((request) => request.includeIds)).toEqual([['8'], ['9']])
  })

  it('looks up more than 100 values in batches the API accepts', async () => {
    const all = items(1000, 1249)
    const { loader, requests, answer } = setup({ selectedIds: all.map((item) => item.id) })

    expect(lookups(requests).map((request) => [request.pageSize, request.includeIds?.length])).toEqual([[100, 100], [100, 100], [50, 50]])
    await answer(1, all.slice(0, 100))
    await answer(2, all.slice(100, 200))
    await answer(3, all.slice(200))

    expect(all.filter((item) => loader.getState().labels.get(item.id) !== item.name)).toEqual([])
  })

  it('publishes a failed lookup as an error, keeps the options, and repeats only the lookup on retry', async () => {
    const { loader, requests, answer, fail, shown } = setup({ selectedIds: ['9'] })
    await answer(0, items(1, 2), 20)
    await fail(1, 503)
    expect(loader.getState()).toMatchObject({ loading: undefined, error: error(503) })
    expect(shown()).toEqual(['1', '2'])

    loader.retry()
    expect(loader.getState().error).toBeUndefined()
    await answer(2, items(9, 9))

    expect(requests).toHaveLength(3)
    expect(requests[2].includeIds).toEqual(['9'])
    expect(loader.getState().labels.get('9')).toBe('Item 9')
  })

  it('repeats both when a page and a lookup failed', async () => {
    const { loader, requests, fail } = setup({ selectedIds: ['9'] })
    await fail(0, 500)
    await fail(1, 503)

    loader.retry()

    expect(requests.slice(2)).toEqual(requests.slice(0, 2))
    expect(loader.getState().error).toBeUndefined()
  })

  it('keeps the error of a failed lookup through a new search', async () => {
    const { loader, answer, fail } = setup({ selectedIds: ['9'] })
    await answer(0, items(1, 2), 20)
    await fail(1, 503)

    loader.search('item')
    await answer(2, items(1, 2), 2)

    expect(loader.getState().error).toEqual(error(503))
  })

  it('drops the error of a failed lookup once a page brings the name, or the value is no longer asked for', async () => {
    const found = setup({ selectedIds: ['2'] })
    await found.fail(1)
    await found.answer(0, items(1, 2), 20)
    expect(found.loader.getState().error).toBeUndefined()

    const removed = setup({ selectedIds: ['9'] })
    await removed.answer(0, items(1, 2), 20)
    await removed.fail(1)
    removed.update({ selectedIds: [] })
    expect(removed.loader.getState().error).toBeUndefined()
  })

  it('looks up again, with new filters, only what is still missing, and drops the answer for the old ones', async () => {
    const { loader, requests, answer, update } = setup({ selectedIds: ['8', '9'], filters: { tenantId: 't1' } })
    await answer(1, items(8, 8))

    update({ filters: { tenantId: 't2' }, selectedIds: ['8', '9', '10'] })
    expect(lookups(requests).slice(1)).toEqual([{ page: 1, pageSize: 2, includeIds: ['9', '10'], tenantId: 't2' }])

    update({ filters: { tenantId: 't3' } })
    await answer(3, items(9, 10))

    expect(loader.getState().labels.has('9')).toBe(false)
  })

  it('repeats only the batch that failed', async () => {
    const all = items(1000, 1149)
    const { loader, requests, answer, fail } = setup({ selectedIds: all.map((item) => item.id) })
    await answer(0, items(1, 2), 200)
    await answer(1, all.slice(0, 100))
    await fail(2)

    loader.retry()
    await answer(3, all.slice(100))

    expect(requests).toHaveLength(4)
    expect(requests[3]).toEqual(requests[2])
    expect(all.filter((item) => loader.getState().labels.get(item.id) !== item.name)).toEqual([])
  })

  it('starts the options over when the tenant changes, and asks it for a value the one before did not have', async () => {
    const { loader, requests, answer, update, shown } = setup({ selectedIds: ['1', '9'], filters: { tenantId: 't1' } })
    await answer(0, items(1, 2), 2)
    await answer(1, items(1, 1))

    update({ filters: { tenantId: 't2' } })

    expect(shown()).toEqual([])
    expect(requests.slice(2)).toEqual([{ page: 1, pageSize: 2, tenantId: 't2' }, { page: 1, pageSize: 1, includeIds: ['9'], tenantId: 't2' }])
    await answer(2, items(8, 9), 2)
    expect(shown()).toEqual(['8', '9'])
    expect(loader.getState().labels.get('9')).toBe('Item 9')
  })

  it('sends nothing and tells nobody when the same values are passed again', async () => {
    const { loader, requests, answer, update } = setup({ selectedIds: ['9'] })
    await answer(0, items(1, 2), 20)
    await answer(1, items(9, 9))
    const listener = vi.fn()
    loader.subscribe(listener)

    update({ selectedIds: ['9'] })

    expect(requests).toHaveLength(2)
    expect(listener).not.toHaveBeenCalled()
  })

  it('keeps the name of an option the person picked after a new search', async () => {
    const { loader, answer } = setup()
    await answer(0, items(1, 2), 2)

    loader.search('other')
    await answer(1, items(3, 4), 2)

    expect(loader.getState().labels.get('1')).toBe('Item 1')
  })
})
