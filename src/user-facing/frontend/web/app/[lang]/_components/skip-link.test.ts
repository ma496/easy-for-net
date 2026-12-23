import { readFileSync } from 'node:fs'
import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it, vi } from 'vitest'
import { MAIN_CONTENT_ID, SkipLink } from './skip-link'

vi.mock('@/i18n', () => ({ useTranslation: () => ({ t: () => '' }) }))

const read = (path: string) => readFileSync(new URL(path, import.meta.url), 'utf8')

describe('SkipLink', () => {
  it('jumps to the <main> of both shells, which can take the focus', () => {
    expect(renderToStaticMarkup(createElement(SkipLink))).toContain(`href="#${MAIN_CONTENT_ID}"`)
    expect(read('../../../components/layouts/main-content.tsx')).toMatch(new RegExp(`<main id="${MAIN_CONTENT_ID}" tabIndex=\\{-1\\}`))
    expect(read('../(site)/layout.tsx')).toMatch(/<main id=\{MAIN_CONTENT_ID\} tabIndex=\{-1\}/)
  })

  it('comes first in both shells, before the sidebar and the header', () => {
    expect(read('../admin/layout.tsx')).toMatch(/<MainContainer>\s*<SkipLink \/>/)
    expect(read('../(site)/layout.tsx')).toMatch(/<SkipLink \/>\s*<SiteHeader \/>/)
  })

  it('shows above the sidebar, on a scrolled page too', () => {
    expect(renderToStaticMarkup(createElement(SkipLink))).toMatch(/class="[^"]*focus:fixed [^"]*focus:z-60 /)
  })
})
