import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it, vi } from 'vitest'
import { countFilters, emptyFilters, syncFilterDraft, useFilterDraft, type FilterDraftState } from './use-filter-draft'

interface Filters {
  isActive: string
  roleId: string
}

const none: Filters = { isActive: '', roleId: '' }

const closed = (draft = none): FilterDraftState<Filters> => ({ isOpen: false, draft, syncedKey: null })

/** The state once the panel has opened over the applied filters. */
const opened = (applied: Filters) => syncFilterDraft({ ...closed(), isOpen: true }, applied)

describe('syncFilterDraft', () => {
  it('takes the applied filters when the panel opens', () => {
    expect(opened({ isActive: 'true', roleId: '' }).draft).toEqual({ isActive: 'true', roleId: '' })
  })

  it('leaves an edited draft alone while the applied filters stay the same', () => {
    const edited = { ...opened(none), draft: { isActive: 'false', roleId: '' } }

    expect(syncFilterDraft(edited, { ...none })).toBe(edited)
  })

  it('follows the applied filters when they change under an open panel, as Back does', () => {
    const edited = { ...opened(none), draft: { isActive: 'false', roleId: '' } }

    expect(syncFilterDraft(edited, { isActive: '', roleId: 'role-1' }).draft).toEqual({ isActive: '', roleId: 'role-1' })
  })

  it('leaves a closed panel alone', () => {
    const state = closed()

    expect(syncFilterDraft(state, { isActive: 'true', roleId: '' })).toBe(state)
  })

  it('drops an edit that was never applied when the panel is opened again', () => {
    const edited = { ...opened(none), draft: { isActive: 'false', roleId: '' } }
    const closedAgain = syncFilterDraft({ ...edited, isOpen: false }, none)

    expect(syncFilterDraft({ ...closedAgain, isOpen: true }, none).draft).toEqual(none)
  })

  it('settles, so that a render which syncs is not repeated', () => {
    const state = opened({ isActive: 'true', roleId: '' })

    expect(syncFilterDraft(state, { isActive: 'true', roleId: '' })).toBe(state)
  })
})

describe('emptyFilters', () => {
  it('empties every filter', () => {
    expect(emptyFilters({ isActive: 'true', roleId: 'role-1' })).toEqual(none)
  })
})

describe('countFilters', () => {
  it('counts the filters that hold something', () => {
    expect(countFilters(none)).toBe(0)
    expect(countFilters({ isActive: 'false', roleId: '' })).toBe(1)
    expect(countFilters({ isActive: 'false', roleId: 'role-1' })).toBe(2)
  })
})

describe('useFilterDraft', () => {
  type Draft = ReturnType<typeof useFilterDraft<Filters>>

  /** Runs the steps one render after another, as a user would take them, and answers what the last render gave. */
  const take = (applied: Filters, ...steps: ((filters: Draft) => void)[]) => {
    const calls: string[] = []
    const apply = vi.fn((_draft: Filters) => void calls.push('apply'))
    const url = { resetPage: () => void calls.push('resetPage'), filters: { clearFilters: () => void calls.push('clearFilters') } }
    let filters: Draft | undefined
    const Screen = () => {
      filters = useFilterDraft({ url, applied, apply })
      // Setting state while rendering renders again at once, which is what makes this work without a DOM.
      steps.shift()?.(filters)
      return null
    }
    renderToStaticMarkup(createElement(Screen))
    return { filters: filters!, apply, calls }
  }

  const open = ({ button }: Draft) => button.onToggle()
  const choose = ({ panel }: Draft) => panel.onChange({ ...panel.filters, roleId: 'role-1' })

  it('opens over the applied filters, which the button counts', () => {
    const { filters } = take({ isActive: 'true', roleId: '' }, open)

    expect(filters.isOpen).toBe(true)
    expect(filters.panel.filters).toEqual({ isActive: 'true', roleId: '' })
    expect(filters.button).toMatchObject({ isOpen: true, activeFiltersCount: 1 })
  })

  it('applies nothing while the filters are being chosen', () => {
    const { filters, calls } = take(none, open, choose)

    expect(filters.panel.filters).toEqual({ isActive: '', roleId: 'role-1' })
    expect(filters.button.activeFiltersCount).toBe(0)
    expect(calls).toEqual([])
  })

  it('applies the draft on a search, goes to the first page and closes', () => {
    const { filters, apply, calls } = take(none, open, choose, ({ panel }) => panel.onSearch())

    expect(apply).toHaveBeenCalledExactlyOnceWith({ isActive: '', roleId: 'role-1' })
    expect(calls).toEqual(['apply', 'resetPage'])
    expect(filters.isOpen).toBe(false)
  })

  it('empties the draft and the applied filters on a clear, goes to the first page and stays open', () => {
    const { filters, calls } = take({ isActive: 'true', roleId: '' }, open, ({ panel }) => panel.onClear())

    expect(filters.panel.filters).toEqual(none)
    expect(calls).toEqual(['clearFilters', 'resetPage'])
    expect(filters.isOpen).toBe(true)
  })
})
