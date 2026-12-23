import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it, vi } from 'vitest'
import { TreeView } from './treeview'

// No keys are served, so every name below is the inline English default.
vi.mock('@/i18n', () => ({ useTranslation: () => ({ t: () => '' }) }))

const data = [{ id: '1', label: 'Documents', children: [{ id: '2', label: 'Report' }] }]
const render = (props: Partial<Parameters<typeof TreeView>[0]> = {}) => renderToStaticMarkup(createElement(TreeView, { data, ...props }))
const buttons = (html: string) => html.match(/<button[^>]*>/g) ?? []

describe('TreeView', () => {
  it('gives only a node with children an expand button, which names it and says whether it is open', () => {
    const closed = buttons(render())
    expect(closed).toHaveLength(1)
    expect(closed[0]).toContain('aria-label="Items in Documents"')
    expect(closed[0]).toContain('aria-expanded="false"')

    expect(buttons(render({ expandAll: true }))[0]).toContain('aria-expanded="true"')
  })

  it('makes a label a button only when a click on it does something', () => {
    expect(render()).toMatch(/<span id="[^"]+">Report<\/span>/)
    expect(render({ onNodeClick: () => {} })).toMatch(/<button type="button" id="[^"]+"[^>]*>Report<\/button>/)
  })

  it('names each checkbox after its own label, also when two trees share node ids', () => {
    const html = renderToStaticMarkup(createElement('div', null, createElement(TreeView, { data, enableSelection: true }), createElement(TreeView, { data, enableSelection: true })))
    const labels = [...html.matchAll(/<span id="([^"]+)">/g)].map((match) => match[1])

    expect([...html.matchAll(/aria-labelledby="([^"]+)"/g)].map((match) => match[1])).toEqual(labels)
    expect(new Set(labels).size).toBe(4)
  })
})
