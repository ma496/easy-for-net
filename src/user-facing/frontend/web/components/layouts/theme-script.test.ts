import { readFileSync } from 'node:fs'
import type { ReactElement } from 'react'
import { describe, expect, it } from 'vitest'
import { ThemeScript } from './theme-script'

/** The <script> element ThemeScript renders, rendered on the server (`window` is undefined here). */
const render = (nonce?: string) => ThemeScript({ nonce }) as ReactElement<{ nonce?: string; type: string }>

describe('ThemeScript', () => {
  it('carries the response nonce, so the Content-Security-Policy lets it run', () => {
    const script = render('abc123==')

    expect(script.type).toBe('script')
    expect(script.props.nonce).toBe('abc123==')
    expect(script.props.type).toBe('text/javascript')
  })

  it('renders without a nonce when the request had none', () => {
    expect(render().props.nonce).toBeUndefined()
  })
})

describe('the root layout', () => {
  it('hands the proxy nonce to the theme script', () => {
    const layout = readFileSync(new URL('../../app/[lang]/layout.tsx', import.meta.url), 'utf8')

    expect(layout).toMatch(/const nonce = \(await headers\(\)\)\.get\(NONCE_HEADER\)/)
    expect(layout).toContain('<ThemeScript nonce={nonce} />')
  })
})
