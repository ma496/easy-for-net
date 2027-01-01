import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it, vi } from 'vitest'
import { LazyOptionList, type LazyOptionListProps } from './lazy-option-list'

// No keys are served, so every text below is the inline English default.
vi.mock('@/i18n', () => ({ useTranslation: () => ({ t: () => '', i18n: { language: 'en' } }) }))

const options = [
  { label: 'Red', value: 'r' },
  { label: 'Green', value: 'g' },
]

/** A refusal as the API sends it, its reason already translated. */
const error = { status: 400, data: { errors: [{ name: '', code: 'busy', reason: 'Bitte warten' }] } }

const render = (props: Partial<LazyOptionListProps> = {}) =>
  renderToStaticMarkup(createElement(LazyOptionList, { options: [], loading: undefined, error: undefined, isSelected: () => false, onSelect: () => {}, onRetry: () => {}, ...props }))

const rows = (html: string) => html.match(/<li.*?<\/li>/g) ?? []
const textOf = (html: string) => html.replace(/<[^>]*>/g, '')

/** What each row is to the person: its text, or `loading` for the row that holds only the spinner's drawing. */
const shown = (html: string) => rows(html).map((row) => textOf(row) || (row.includes('<svg') ? 'loading' : ''))

const retryButton = /<button[^>]*type="button"[^>]*>.*Retry<\/button>/

describe('LazyOptionList', () => {
  it('shows that the first page is loading, and does not call the list empty meanwhile', () => {
    expect(shown(render({ loading: 'first' }))).toEqual(['loading'])
  })

  it('says so when there are no options', () => {
    expect(shown(render())).toEqual(['No options'])
  })

  it('shows a later page loading below the options', () => {
    expect(shown(render({ options, loading: 'more' }))).toEqual(['Red', 'Green', 'loading'])
  })

  it('shows why the first page failed, and a Retry button, in place of the options', () => {
    const html = render({ error })

    expect(html).toMatch(/role="alert".*Bitte warten/)
    expect(html).toMatch(retryButton)
    expect(html).not.toContain('No options')
  })

  it('shows why a later page failed, and a Retry button, below the options already loaded', () => {
    const html = render({ options, error })

    const belowOptions = html.slice(html.indexOf('Green'))
    expect(shown(html).slice(0, 2)).toEqual(['Red', 'Green'])
    expect(belowOptions).toMatch(/role="alert".*Bitte warten/)
    expect(belowOptions).toMatch(retryButton)
  })

  it('highlights the selected row and adds no text to it', () => {
    const html = render({ options, isSelected: (value) => value === 'g' })

    // Only the class shows the highlight.
    expect(rows(html).map((row) => row.includes('bg-primary/10'))).toEqual([false, true])
    expect(shown(html)).toEqual(['Red', 'Green'])
  })

  it('marks only the selected rows with a checkbox, and only in a list of several choices', () => {
    const isSelected = (value: string) => value === 'g'
    const [red, green] = rows(render({ options, isSelected, multiple: true }))

    expect(green).toMatch(/<input type="checkbox"[^>]* checked=""/)
    expect(red).not.toContain('<input')
    expect(render({ options, isSelected })).not.toContain('<input')
  })
})
