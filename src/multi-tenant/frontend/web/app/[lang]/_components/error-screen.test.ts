import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { ErrorScreen } from './error-screen'

const { location } = vi.hoisted(() => ({ location: { pathname: '/users', language: 'en' } }))

vi.mock('next/navigation', () => ({ usePathname: () => location.pathname, useRouter: () => ({}) }))
vi.mock('./brand-mark', () => ({ BrandMark: () => null }))
vi.mock('./site-controls', () => ({ SiteControls: () => null }))
vi.mock('@/i18n', async () => {
  const { withLocale, withoutLocale } = await import('@/i18n/locale-path')
  const { i18nConfig } = await import('@/i18n/config')
  return { withLocale, withoutLocale, i18nConfig, useTranslation: () => ({ t: () => '', i18n: { language: location.language } }) }
})

const render = (props: Partial<Parameters<typeof ErrorScreen>[0]> = {}) =>
  renderToStaticMarkup(createElement(ErrorScreen, { error: new Error('secret-message'), retry: () => {}, frame: 'content', ...props }))

beforeEach(() => {
  location.pathname = '/users'
  location.language = 'en'
})

describe('ErrorScreen', () => {
  it.each(['page', 'content'] as const)('never shows what the error says in the %s frame', (frame) => {
    const error = Object.assign(new Error('secret-message'), { name: 'SecretName', stack: 'secret-stack', digest: '1234567890' })
    const html = render({ frame, error })

    expect(html).toContain('Something went wrong')
    expect(html).not.toMatch(/secret/i)
  })

  it('shows the reference of a server error, and no label for one without', () => {
    expect(render({ error: { digest: '1234567890' } })).toMatch(/send this reference to support:.*1234567890/)
    expect(render()).not.toContain('reference to support')
  })

  it('has a main landmark only as a page of its own, since a shell has one already', () => {
    expect(render({ frame: 'page' }).match(/<main/g)).toHaveLength(1)
    expect(render({ frame: 'content' })).not.toContain('<main')
  })

  it('leads home in the current language', () => {
    expect(render()).toContain('href="/"')
    location.language = 'ar'
    location.pathname = '/ar/users'
    expect(render()).toContain('href="/ar"')
    expect(render({ homeHref: '/admin' })).toContain('href="/ar/admin"')
  })

  it.each([
    ['/', '/'],
    ['/ar', '/'],
    ['/ar/admin', '/admin'],
  ])('has no way home on %s when home is %s', (pathname, homeHref) => {
    location.pathname = pathname
    expect(render({ homeHref })).not.toContain('<a ')
  })
})
