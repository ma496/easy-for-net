'use client'

import { useState } from 'react'

/** A filter panel's fields as texts, where an empty one is no filter. */
type FilterTexts<T> = { [K in keyof T]: string }

/** What {@link useFilterDraft} keeps: whether the panel is open, and the filters as edited in it. */
export interface FilterDraftState<T> {
  isOpen: boolean
  draft: T
  /** The applied filters the draft was last taken from; null while the panel is closed. */
  syncedKey: string | null
}

/**
 * The state a render starts from: while the panel is open, the draft is taken from the applied filters each time
 * those change, opening included. Answers the same state when there is nothing to take.
 */
export const syncFilterDraft = <T>(state: FilterDraftState<T>, applied: T): FilterDraftState<T> => {
  const key = state.isOpen ? JSON.stringify(applied) : null
  if (key === state.syncedKey) return state
  return { ...state, syncedKey: key, draft: key === null ? state.draft : applied }
}

/** The same filters, each of them empty. */
export const emptyFilters = <T extends FilterTexts<T>>(filters: T): T => Object.fromEntries(Object.keys(filters).map((key) => [key, ''])) as T

/** How many of the filters hold something. */
export const countFilters = <T extends FilterTexts<T>>(filters: T): number => Object.values(filters).filter(Boolean).length

/** Options of {@link useFilterDraft}. */
interface FilterDraftOptions<T> {
  /** The table's address state, from `useTableUrlState`. */
  url: { resetPage: () => void; filters: { clearFilters: () => void } }
  /** The filters the address holds now, as the panel's texts. */
  applied: T
  /** Writes the draft to the address, with `url.filters.setMany`; null clears a filter. */
  apply: (draft: T) => unknown
}

/**
 * The filters being edited in a list's filter panel, kept apart from the applied ones, which live in the address.
 * Searching applies the draft and closes the panel; clearing empties both and leaves it open. Either goes back to
 * the first page.
 *
 * - `button`: the props of `DataTableFilterButton`.
 * - `panel`: the props of the screen's own filter panel, to render while `isOpen`.
 */
export function useFilterDraft<T extends FilterTexts<T>>({ url, applied, apply }: FilterDraftOptions<T>) {
  const [stored, setState] = useState<FilterDraftState<T>>({ isOpen: false, draft: applied, syncedKey: null })
  // Adjusted while rendering, so that no frame shows an outdated draft.
  const state = syncFilterDraft(stored, applied)
  if (state !== stored) setState(state)

  const { isOpen, draft } = state

  return {
    isOpen,
    button: {
      isOpen,
      onToggle: () => setState((current) => ({ ...current, isOpen: !current.isOpen })),
      activeFiltersCount: countFilters(applied),
    },
    panel: {
      filters: draft,
      onChange: (filters: T) => setState((current) => ({ ...current, draft: filters })),
      onSearch: () => {
        apply(draft)
        url.resetPage()
        setState((current) => ({ ...current, isOpen: false }))
      },
      onClear: () => {
        setState((current) => ({ ...current, draft: emptyFilters(applied) }))
        url.filters.clearFilters()
        url.resetPage()
      },
    },
  }
}
