import type { ApiError } from '@/lib/utils'
import type { ListDto, ListRequestDto } from '@/store/api'

/** One option of a lazy select. */
export interface LazyOption {
  label: string
  value: string
  disabled?: boolean
}

/** The fields of a list request that the loader sets itself. */
type OwnedField = 'page' | 'pageSize' | 'search' | 'includeIds'

/**
 * What a caller may add to every request of a lazy select: the endpoint's request without the fields the loader sets,
 * and without `all`, which would switch the API's paging off.
 */
export type OptionFilters<TRequest> = Omit<TRequest, OwnedField | 'all'>

/** What the loader needs from the field, which may pass new functions on every render. */
export interface OptionLoaderInputs<TItem, TRequest> {
  /** Sends one request. It answers a failure as `error` rather than throwing. */
  fetch: (request: TRequest) => PromiseLike<{ data?: ListDto<TItem>; error?: ApiError }>
  getLabel: (item: TItem) => string
  getValue: (item: TItem) => string
  isDisabled?: (item: TItem) => boolean
  pageSize: number
  /** Sent with every request. Compared by content, so an equal object built on every render changes nothing. */
  filters?: OptionFilters<TRequest>
  /** The values to show by name although no loaded page may hold them. Compared by content too. */
  selectedIds?: string[]
}

/** What the loader publishes. */
export interface OptionLoaderState {
  /** The options of the current search, in the order of their pages. */
  options: LazyOption[]
  /** Whether a further page may hold more options. */
  hasMore: boolean
  /** Which page is on its way: the first, which has no options yet, or a later one. */
  loading: 'first' | 'more' | undefined
  /** Why the last page, or the lookup of a preselected value, failed. `retry` repeats what failed. */
  error: ApiError
  /** The name of every value seen so far, by value. It outlives a search, so a picked option stays named. */
  labels: ReadonlyMap<string, string>
}

/** The most `includeIds` the API takes in one request. */
const MAX_INCLUDE_IDS = 100

/** The same text for filters that ask the API for the same thing: the order of the keys and undefined values do not count. */
const contentOf = (filters: object = {}) =>
  JSON.stringify(filters, (_key, value) => (value && typeof value === 'object' && !Array.isArray(value) ? Object.fromEntries(Object.entries(value).sort(([a], [b]) => (a < b ? -1 : 1))) : value))

/**
 * Loads the options of a lazy select: page by page, for the current search and filters, with the names of the
 * preselected values beside them.
 *
 * It lives outside React because each answer belongs to the request that asked for it. Spread over effects, paging and
 * search react to one another's state and to the data reference RTK Query hands back, which stays the same for an
 * unchanged answer, so pages get skipped and lists stay empty. Here the order of events is plain code, and a test can
 * drive it with a fake `fetch` and no browser.
 *
 * Nothing is asked for until the first `update`.
 */
export const createOptionLoader = <TItem, TRequest extends ListRequestDto<string>>() => {
  let inputs: OptionLoaderInputs<TItem, TRequest>
  let state: OptionLoaderState = { options: [], hasMore: true, loading: 'first', error: undefined, labels: new Map() }
  let filters: string | undefined
  let search = ''
  let loadedPages = 0
  let pageError: ApiError
  /** Goes up each time the list starts over, so that an answer to an earlier list can be told apart. */
  let listGeneration = 0
  /** The values looked up with the current filters, each with its error if that failed. New filters bring a new map. */
  let lookups = new Map<string, ApiError>()
  const listeners = new Set<() => void>()

  const missingIds = () => [...new Set(inputs.selectedIds)].filter((id) => !state.labels.has(id))

  /** A failed lookup counts only while its value is still wanted and unnamed. */
  const currentError = () => pageError ?? missingIds().map((id) => lookups.get(id)).find(Boolean)

  const publish = (changes: Partial<OptionLoaderState> = {}) => {
    state = { ...state, ...changes }
    state.error = currentError()
    listeners.forEach((listener) => listener())
  }

  const withLabels = (items: TItem[]) => new Map([...state.labels, ...items.map((item) => [inputs.getValue(item), inputs.getLabel(item)] as const)])

  const send = (request: Pick<ListRequestDto<string>, OwnedField>) => inputs.fetch({ ...inputs.filters, ...request } as TRequest)

  const loadPage = async () => {
    const requestGeneration = listGeneration
    const page = loadedPages + 1
    const { pageSize } = inputs
    pageError = undefined
    publish({ loading: page === 1 ? 'first' : 'more' })

    const { data, error } = await send({ page, pageSize, ...(search && { search }) })
    if (requestGeneration !== listGeneration) return
    // The error goes first: a failed answer can still carry the data of an earlier one.
    if (error) {
      pageError = error
      publish({ loading: undefined })
      return
    }

    loadedPages = page
    const items = data?.items ?? []
    const options = new Map(state.options.map((option) => [option.value, option]))
    items.forEach((item) => {
      const value = inputs.getValue(item)
      if (!options.has(value)) options.set(value, { value, label: inputs.getLabel(item), disabled: inputs.isDisabled?.(item) })
    })
    publish({
      options: [...options.values()],
      hasMore: items.length > 0 && page * pageSize < (data?.total ?? 0),
      loading: undefined,
      labels: withLabels(items),
    })
  }

  const startOver = () => {
    listGeneration++
    loadedPages = 0
    state = { ...state, options: [], hasMore: true }
    void loadPage()
  }

  const lookUpBatch = async (ids: string[]) => {
    const requestLookups = lookups
    ids.forEach((id) => requestLookups.set(id, undefined))

    const { data, error } = await send({ page: 1, pageSize: ids.length, includeIds: ids })
    if (requestLookups !== lookups) return
    if (error) ids.forEach((id) => requestLookups.set(id, error))
    publish(error ? {} : { labels: withLabels(data?.items ?? []) })
  }

  /** Asks for the names still missing, each value once. */
  const lookUp = () => {
    const ids = missingIds().filter((id) => !lookups.has(id))
    for (let start = 0; start < ids.length; start += MAX_INCLUDE_IDS) void lookUpBatch(ids.slice(start, start + MAX_INCLUDE_IDS))
  }

  return {
    getState: () => state,
    /** Calls `listener` after every change of the state, until the returned function is called. */
    subscribe: (listener: () => void) => {
      listeners.add(listener)
      return () => {
        listeners.delete(listener)
      }
    },
    /** Takes what the field was rendered with. Only filters or preselected values that changed in content do anything. */
    update: (next: OptionLoaderInputs<TItem, TRequest>) => {
      inputs = next
      const nextFilters = contentOf(next.filters)
      if (nextFilters !== filters) {
        filters = nextFilters
        lookups = new Map()
        startOver()
      }
      lookUp()
      if (state.error !== currentError()) publish()
    },
    search: (text: string) => {
      const trimmed = text.trim()
      if (trimmed === search) return
      search = trimmed
      startOver()
    },
    /** Loads the next page, unless one is loading, the list has ended or an error waits for `retry`. */
    loadMore: () => {
      if (!state.loading && !state.error && state.hasMore) void loadPage()
    },
    /** Repeats what failed: the page, the lookup of preselected values, or both. */
    retry: () => {
      lookups.forEach((error, id) => error && lookups.delete(id))
      if (pageError) void loadPage()
      else publish()
      lookUp()
    },
  }
}
