'use client'

import { useEffect, useState, useSyncExternalStore } from 'react'
import type { TypedUseLazyQuery } from '@reduxjs/toolkit/query/react'
import type { ListDto, ListRequestDto } from '@/store/api'
import { useDebounce } from '@/hooks'
import { createOptionLoader, type OptionLoaderInputs } from './option-loader'

/** Options of {@link useOptionLoader}: what the loader needs, with the endpoint's hook in place of the fetch. */
export interface UseOptionLoaderOptions<TItem, TRequest> extends Omit<OptionLoaderInputs<TItem, TRequest>, 'fetch'> {
  /** The endpoint's lazy query hook. */
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  useLazyQuery: TypedUseLazyQuery<ListDto<TItem>, TRequest, any>
}

/**
 * Connects a field to an option loader of its own: it sends the loader's requests through the endpoint's lazy query hook
 * and holds the text of the search box, which the loader gets once the typing pauses. The first page loads on mount.
 * `searched` tells whether the options are those of a search rather than the whole list.
 */
export const useOptionLoader = <TItem, TRequest extends ListRequestDto<string>>({ useLazyQuery, ...inputs }: UseOptionLoaderOptions<TItem, TRequest>) => {
  const [loader] = useState(() => createOptionLoader<TItem, TRequest>())
  const state = useSyncExternalStore(loader.subscribe, loader.getState, loader.getState)
  const [trigger] = useLazyQuery()
  const [search, setSearch] = useState('')
  const debouncedSearch = useDebounce(search, 500)

  // After every render: the loader itself tells whether anything changed.
  useEffect(() => {
    loader.update({
      ...inputs,
      fetch: async (request) => {
        const fetching = trigger(request)
        const answer = await fetching
        // Let go of the answer, or a later change to the list would ask for this page again with nobody reading it.
        fetching.unsubscribe()
        return answer
      },
    })
  })

  useEffect(() => loader.search(debouncedSearch), [loader, debouncedSearch])

  return { ...state, search, setSearch, searched: debouncedSearch.trim() !== '', loadMore: loader.loadMore, retry: loader.retry }
}
