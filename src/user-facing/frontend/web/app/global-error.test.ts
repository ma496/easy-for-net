import { readFileSync } from 'node:fs'
import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it } from 'vitest'
import GlobalError from './global-error'

const render = (error: unknown) => renderToStaticMarkup(createElement(GlobalError, { error }))

describe('GlobalError', () => {
  it('never shows what the error says', () => {
    const error = Object.assign(new Error('secret-message'), { name: 'SecretName', stack: 'secret-stack', digest: '1234567890' })
    const html = render(error)

    expect(html).toContain('Something went wrong')
    expect(html).not.toMatch(/secret/i)
  })

  it('shows the reference of a server error, and no label for one without', () => {
    expect(render({ digest: '1234567890' })).toMatch(/send this reference to support:.*1234567890/)
    expect(render(new Error('x'))).not.toContain('reference to support')
  })

  it('renders its stylesheet unescaped and no script, which the Content-Security-Policy would block', () => {
    const html = render(null)

    expect(html).toContain('font-family: system-ui, sans-serif;')
    expect(html).not.toMatch(/<script|<link|<img/)
  })

  // The dictionary, the providers or the API may be what failed.
  it('depends on nothing of the app but the digest helper', () => {
    const source = readFileSync(new URL('./global-error.tsx', import.meta.url), 'utf8')
    const imports = [...source.matchAll(/^import .* from '(.+)'$/gm)].map((match) => match[1])

    expect(imports).toEqual(['react', '@/lib/utils/error-digest'])
  })
})
