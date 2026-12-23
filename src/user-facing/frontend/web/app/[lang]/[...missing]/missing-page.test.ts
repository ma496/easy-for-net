import { existsSync, readFileSync } from 'node:fs'
import { describe, expect, it } from 'vitest'
import MissingPage from './page'

describe('MissingPage', () => {
  // A path no route matches must render its 404 per request (so it carries the CSP nonce), never Next's
  // prebuilt `_not-found` page: the catch-all answers it by calling `notFound()`.
  it('answers every unmatched locale path with the 404 view', () => {
    let thrown: unknown
    try {
      MissingPage()
    } catch (error) {
      thrown = error
    }

    expect((thrown as { digest?: string } | undefined)?.digest).toMatch(/;404$/)
  })
})

describe('what wraps the catch-all', () => {
  // `notFound()` answers 404 only before the response starts streaming, and a Suspense boundary above the
  // page - a `loading.tsx` on `[lang]`, or one in the root layout or its providers - starts it first,
  // turning every 404 into a 200 with `noindex` (a soft 404).
  const source = (path: string) => readFileSync(new URL(path, import.meta.url), 'utf8')

  // The public site is held to the same rule: search engines see the status of its pages.
  it.each(['../', '../(site)/'])('has no loading boundary on %s', (segment) => {
    expect(existsSync(new URL(`${segment}layout.tsx`, import.meta.url))).toBe(true)
    expect(existsSync(new URL(`${segment}loading.tsx`, import.meta.url))).toBe(false)
  })

  it.each(['../layout.tsx', '../../../components/layouts/provider-component.tsx', '../../../components/layouts/translation-provider.tsx'])('has no Suspense boundary in %s', (path) => {
    expect(source(path)).not.toMatch(/<Suspense\b/)
  })
})
