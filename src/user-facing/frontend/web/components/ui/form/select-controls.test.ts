import { readdirSync, readFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import { Formik } from 'formik'
import { createElement, type ReactNode } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it, vi } from 'vitest'
import { FormLazyMultiSelect } from './form-lazy-multi-select'
import { FormLazySelect } from './form-lazy-select'
import { FormMultiSelect } from './form-multi-select'
import { FormSelect } from './form-select'
import { MultiSelect } from './multi-select'
import { Select } from './select'
import { ignoreHeldEnter } from './select-controls'

// No keys are served, so every name below is the inline English default.
vi.mock('@/i18n', () => ({ useTranslation: () => ({ t: () => '', i18n: { language: 'en' } }) }))
vi.mock('@/store/hooks', () => ({ useAppSelector: () => 'ltr' }))
vi.mock('@/hooks', () => ({ useDropdownPosition: () => undefined, useDebounce: (value: unknown) => value }))
vi.mock('..', () => ({ Loader: () => null }))

const options = [
  { label: 'Red', value: 'r' },
  { label: 'Green', value: 'g' },
  { label: 'Blue', value: 'b' },
]

// eslint-disable-next-line @typescript-eslint/no-explicit-any
const useLazyQuery: any = () => [() => {}, { data: undefined, isFetching: false }]
const lazy = { useLazyQuery, getLabel: () => '', getValue: () => '', pageSize: 10 }

const inForm = (value: unknown, field: ReactNode) => renderToStaticMarkup(createElement(Formik, { initialValues: { color: value }, onSubmit: () => {} }, field))

interface Shared {
  label?: string
  disabled?: boolean
}
const single: Record<string, (value: string, props?: Shared) => string> = {
  Select: (value, props) => renderToStaticMarkup(createElement(Select, { name: 'color', options, value, onChange: () => {}, ...props })),
  FormSelect: (value, props) => inForm(value, createElement(FormSelect, { name: 'color', options, ...props })),
  FormLazySelect: (value, props) => inForm(value, createElement(FormLazySelect, { name: 'color', ...lazy, ...props })),
}
const multiple: Record<string, (value: string[], props?: Shared) => string> = {
  MultiSelect: (value, props) => renderToStaticMarkup(createElement(MultiSelect, { name: 'color', options, value, ...props })),
  FormMultiSelect: (value, props) => inForm(value, createElement(FormMultiSelect, { name: 'color', options, ...props })),
  FormLazyMultiSelect: (value, props) => inForm(value, createElement(FormLazyMultiSelect, { name: 'color', ...lazy, ...props })),
}

const buttons = (html: string) => html.match(/<button[^>]*>/g) ?? []
const names = (html: string) => buttons(html).map((tag) => /aria-label="([^"]*)"/.exec(tag)?.[1])

/** The most buttons open at one point of the markup: 2 means one sits inside another. */
const buttonDepth = (html: string) => {
  let depth = 0
  let deepest = 0
  for (const tag of html.match(/<\/?button\b/g) ?? []) {
    depth += tag === '<button' ? 1 : -1
    deepest = Math.max(deepest, depth)
  }
  return deepest
}

describe('select buttons', () => {
  it('are real buttons: no form control stands in for one with role="button"', () => {
    const directory = fileURLToPath(new URL('.', import.meta.url))
    const offenders = readdirSync(directory).filter((file) => file.endsWith('.tsx') && /role=["'{]+button/.test(readFileSync(`${directory}/${file}`, 'utf8')))

    expect(offenders).toEqual([])
  })

  describe.each(Object.entries(single))('%s', (_, render) => {
    it('puts a clear button named after the field beside the trigger', () => {
      const html = render('r', { label: 'Color' })

      expect(names(html)).toEqual([undefined, 'Clear Color'])
      expect(buttonDepth(html)).toBe(1)
    })

    it('has nothing to clear while empty', () => {
      expect(buttons(render('', { label: 'Color' }))).toHaveLength(1)
    })
  })

  describe.each(Object.entries(multiple))('%s', (_, render) => {
    it('puts a clear button named after the field beside the trigger', () => {
      const html = render(['r', 'g'], { label: 'Color' })

      expect(names(html).at(-1)).toBe('Clear Color')
      expect(buttonDepth(html)).toBe(1)
    })

    it('has nothing to clear while empty', () => {
      expect(buttons(render([], { label: 'Color' }))).toHaveLength(1)
    })
  })

  it.each(['MultiSelect', 'FormMultiSelect'])('names each chip button of %s after its option, between the trigger and clear', (name) => {
    expect(names(multiple[name](['g', 'r'], { label: 'Color' }))).toEqual([undefined, 'Remove Red', 'Remove Green', 'Clear Color'])
  })

  it('names the clear button after the selected option, else the selection, when the field has no label', () => {
    expect(names(single.Select('r')).at(-1)).toBe('Clear Red')
    expect(names(multiple.MultiSelect(['r'])).at(-1)).toBe('Clear selection')
  })

  it.each([...Object.entries(single).map(([name, render]) => [name, () => render('r', { disabled: true })] as const), ...Object.entries(multiple).map(([name, render]) => [name, () => render(['r', 'g'], { disabled: true })] as const)])(
    'takes every button of a disabled %s out of reach',
    (_, render) => {
      const tags = buttons(render())

      expect(tags.length).toBeGreaterThan(1)
      expect(tags.filter((tag) => !/ disabled=""/.test(tag))).toEqual([])
    },
  )

  it('never submit the form they sit in', () => {
    const html = [...Object.values(single).map((render) => render('r')), ...Object.values(multiple).map((render) => render(['r', 'g']))].join('')

    expect(buttons(html).filter((tag) => !tag.includes('type="button"'))).toEqual([])
  })

  it('ignore Enter while it is held, and nothing else', () => {
    const prevented = (key: string, repeat: boolean) => {
      const preventDefault = vi.fn()
      ignoreHeldEnter({ key, repeat, preventDefault } as unknown as React.KeyboardEvent)
      return preventDefault.mock.calls.length > 0
    }

    expect(prevented('Enter', true)).toBe(true)
    expect(prevented('Enter', false)).toBe(false)
    expect(prevented('Tab', true)).toBe(false)
  })
})
