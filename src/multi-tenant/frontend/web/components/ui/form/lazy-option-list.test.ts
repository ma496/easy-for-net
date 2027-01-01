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
const spinner = 'animate-spin'

describe('LazyOptionList', () => {
  it('shows that the first page is loading, and does not call the list empty meanwhile', () => {
    const html = render({ loading: 'first' })

    expect(html).toContain(spinner)
    expect(html).not.toContain('No options')
  })

  it('says so when there are no options', () => {
    const html = render()

    expect(html).toContain('No options')
    expect(html).not.toContain(spinner)
  })

  it('shows a later page loading below the options', () => {
    const html = render({ options, loading: 'more' })

    expect(html.indexOf(spinner)).toBeGreaterThan(html.indexOf('Green'))
  })

  it('shows why the first page failed, and a Retry button, in place of the options', () => {
    const html = render({ error })

    expect(html).toContain('Bitte warten')
    expect(html).toMatch(/<button[^>]*type="button"[^>]*>.*Retry<\/button>/)
    expect(html).not.toContain('No options')
  })

  it('shows why a later page failed, and a Retry button, below the options already loaded', () => {
    const html = render({ options, error })

    expect(html.indexOf('Bitte warten')).toBeGreaterThan(html.indexOf('Green'))
    expect(html.indexOf('Retry')).toBeGreaterThan(html.indexOf('Green'))
  })

  it('highlights the selected row and adds no text to it', () => {
    const [red, green] = rows(render({ options, isSelected: (value) => value === 'g' }))

    expect(green).toContain('bg-primary/10')
    expect(red).not.toContain('bg-primary/10')
    expect(green.replace(/<[^>]*>/g, '')).toBe('Green')
  })

  it('marks only the selected rows with a checkbox, and only in a list of several choices', () => {
    const isSelected = (value: string) => value === 'g'
    const [red, green] = rows(render({ options, isSelected, multiple: true }))

    expect(green).toMatch(/<input type="checkbox"[^>]* checked=""/)
    expect(red).not.toContain('<input')
    expect(render({ options, isSelected })).not.toContain('<input')
  })
})
