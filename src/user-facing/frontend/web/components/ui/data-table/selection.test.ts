import { readFileSync } from 'node:fs'
import { describe, expect, it } from 'vitest'
import { pageAfterEmpty, pruneSelection, selectableRowIds, selectAll, selectAllState, selectionViewKey, type SelectionView } from './selection'

const view = (overrides: Partial<SelectionView> = {}): SelectionView => ({
  pagination: { pageIndex: 0, pageSize: 10 },
  sorting: [{ id: 'name', desc: false }],
  scope: '["",""]',
  ...overrides,
})

describe('selectionViewKey', () => {
  it('stays the same for the same view, so a refetch keeps the selection', () => {
    expect(selectionViewKey(view())).toBe(selectionViewKey(view()))
  })

  it.each<[string, Partial<SelectionView>]>([
    ['page', { pagination: { pageIndex: 1, pageSize: 10 } }],
    ['page size', { pagination: { pageIndex: 0, pageSize: 20 } }],
    ['sort column', { sorting: [{ id: 'email', desc: false }] }],
    ['sort direction', { sorting: [{ id: 'name', desc: true }] }],
    ['applied search or filter', { scope: '["ann",""]' }],
  ])('changes with the %s, so the selection clears', (_, change) => {
    expect(selectionViewKey(view(change))).not.toBe(selectionViewKey(view()))
  })
})

describe('selectableRowIds', () => {
  const rows = [
    { id: 'a', locked: false },
    { id: 'b', locked: true },
    { id: 'c', locked: false },
  ]

  it('takes every row when the table blocks none', () => {
    expect(selectableRowIds(rows, (row) => row.id)).toEqual(['a', 'b', 'c'])
  })

  it('leaves out a row with a reason against it', () => {
    expect(selectableRowIds(rows, (row) => row.id, (row) => (row.locked ? 'Locked' : undefined))).toEqual(['a', 'c'])
  })
})

describe('pruneSelection', () => {
  it('drops a row that left the list and keeps the others', () => {
    expect(pruneSelection({ a: true, b: true }, ['b', 'c'])).toEqual({ b: true })
  })

  it('drops a row that can no longer be selected', () => {
    expect(pruneSelection({ a: true }, [])).toEqual({})
  })

  it('returns the same object when every selected row is still there', () => {
    const selection = selectAll(['a'])
    expect(pruneSelection(selection, ['b', 'a'])).toBe(selection)
  })
})

describe('selectAllState', () => {
  it.each([
    ['nothing selected', [], ['a', 'b'], { checked: false, indeterminate: false }],
    ['some selected', ['a'], ['a', 'b'], { checked: false, indeterminate: true }],
    ['every selectable row selected', ['a', 'b'], ['a', 'b'], { checked: true, indeterminate: false }],
    ['nothing selectable', [], [], { checked: false, indeterminate: false }],
  ])('%s', (_, selected, selectable, expected) => {
    expect(selectAllState(selectAll(selected), selectable)).toEqual(expected)
  })
})

describe('pageAfterEmpty', () => {
  it.each([
    ['stays on a page with rows', 3, 23, 2, undefined],
    ['stays on an empty first page', 0, 0, 0, undefined],
    ['goes to the last page that exists', 0, 20, 2, 1],
    ['skips several pages that are gone', 0, 5, 4, 0],
    ['goes to the first page when no row is left', 0, 0, 1, 0],
    ['stays when the count says the page exists', 0, 21, 2, undefined],
  ])('%s', (_, rowsOnPage, rowCount, pageIndex, expected) => {
    expect(pageAfterEmpty(rowsOnPage, rowCount, { pageIndex, pageSize: 10 })).toBe(expected)
  })

  it('stays while the count is not known, as after a list that failed to load', () => {
    expect(pageAfterEmpty(0, undefined, { pageIndex: 2, pageSize: 10 })).toBeUndefined()
  })

  it('is applied by the provider to every table, with row selection or without', () => {
    // Read from the source, because no component is rendered here.
    const provider = readFileSync(new URL('./context.tsx', import.meta.url), 'utf8')
    const correction = provider.split('\n').filter((line) => line.includes('pageAfterEmpty('))

    expect(correction).toHaveLength(1)
    expect(correction[0]).not.toContain('enableRowSelection')
  })
})
