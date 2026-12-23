import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'

/**
 * Pins down that no server message or translated string reaches SweetAlert2 as HTML. A tenant
 * administrator can override any translation (error texts included), so a dialog that parsed one as
 * HTML would run a stored script for every user of the tenant.
 */

const { fire, translate } = vi.hoisted(() => ({
  fire: vi.fn(async (options: Record<string, unknown>) => ({ isConfirmed: true, options })),
  translate: { value: (_key: string): string => '' },
}))

vi.mock('sweetalert2', () => ({
  default: {
    fire,
    mixin: (defaults: Record<string, unknown>) => ({ fire: (options: Record<string, unknown>) => fire({ ...defaults, ...options }) }),
    getContainer: () => null,
  },
}))

vi.mock('@/i18n', () => ({
  getTranslation: () => ({ t: (key: string) => translate.value(key) }),
}))

const payload = '<img src=x onerror=alert(1)>'

/** The smallest stand-in for a DOM element the list builder needs: text is only ever set, never parsed. */
interface FakeElement {
  /** 1, as on every real element: the alert helpers pass on only an element as `html`. */
  nodeType: 1
  tagName: string
  style: Record<string, string>
  textContent: string
  children: FakeElement[]
  appendChild(child: FakeElement): FakeElement
}

const fakeDocument = {
  createElement(tagName: string): FakeElement {
    const element: FakeElement = {
      nodeType: 1,
      tagName: tagName.toUpperCase(),
      style: {},
      textContent: '',
      children: [],
      appendChild(child) {
        element.children.push(child)
        return child
      },
    }
    return element
  },
}

/** The options SweetAlert2 was last given. */
const lastOptions = (): Record<string, unknown> => fire.mock.calls.at(-1)![0]

/** The string options SweetAlert2 parses as HTML; none may carry the payload unescaped. */
const htmlStringOptions = ['title', 'html', 'footer', 'iconHtml', 'loaderHtml', 'closeButtonHtml', 'confirmButtonText', 'cancelButtonText', 'denyButtonText']

const expectNoHtmlString = (options: Record<string, unknown>): void => {
  for (const key of htmlStringOptions) {
    const value = options[key]
    if (typeof value === 'string') expect(value, key).not.toContain('<')
  }
  expect(typeof options.html === 'string').toBe(false)
  expect(options.title).toBeUndefined()
}

beforeEach(() => {
  fire.mockClear()
  translate.value = () => ''
  vi.stubGlobal('document', fakeDocument)
})

afterEach(() => {
  vi.unstubAllGlobals()
})

describe('apiErrorAlert', () => {
  it('shows a server message carrying markup as list text, never as HTML', async () => {
    const { apiErrorAlert } = await import('./api-error-alert')
    apiErrorAlert({ status: 400, data: { status: 400, errors: [{ name: 'name', code: 'x', reason: payload }, { name: '', code: 'y', reason: 'second' }] } })
    await vi.waitFor(() => expect(fire).toHaveBeenCalledTimes(1))

    const options = lastOptions()
    expectNoHtmlString(options)
    const list = options.html as unknown as FakeElement
    expect(list.tagName).toBe('UL')
    expect(list.style.textAlign).toBe('center')
    expect(list.children.map((item) => item.tagName)).toEqual(['LI', 'LI'])
    expect(list.children[0].textContent).toBe(payload)
    expect(list.children[0].children).toHaveLength(0)
    expect(list.children[1].textContent).toBe('second')
  })

  it('shows a translated title carrying markup as titleText', async () => {
    translate.value = () => payload
    const { apiErrorAlert } = await import('./api-error-alert')
    apiErrorAlert({ status: 500, data: undefined })
    await vi.waitFor(() => expect(fire).toHaveBeenCalledTimes(1))

    const options = lastOptions()
    expectNoHtmlString(options)
    expect(options.titleText).toBe(payload)
  })

  it('runs onClose when the dialog closes, or at once when there is no error to show', async () => {
    const { apiErrorAlert } = await import('./api-error-alert')
    const onClose = vi.fn()
    apiErrorAlert({ status: 500, data: undefined }, undefined, onClose)
    await vi.waitFor(() => expect(fire).toHaveBeenCalledTimes(1))
    expect(lastOptions().didClose).toBe(onClose)
    expect(onClose).not.toHaveBeenCalled()

    apiErrorAlert(null, undefined, onClose)
    expect(onClose).toHaveBeenCalledTimes(1)
    expect(fire).toHaveBeenCalledTimes(1)
  })

  it('passes no html when there is no message to list', async () => {
    const { errorMessageList } = await import('./api-error-alert')
    expect(errorMessageList([])).toBeUndefined()
  })
})

describe('notification helpers', () => {
  it('render every default title and button label as text when a translation carries markup', async () => {
    translate.value = () => payload
    const notification = await import('./notification')
    const helpers = [
      notification.sweetAlert,
      notification.successAlert,
      notification.errorAlert,
      notification.warningAlert,
      notification.infoAlert,
      notification.confirmAlert,
      notification.confirmDeleteAlert,
    ]
    for (const helper of helpers) {
      await helper({ text: payload })
      const options = lastOptions()
      expectNoHtmlString(options)
      expect(options.text).toBe(payload)
      expect(options.confirmButtonText).toBe(notification.escapeHtml(payload))
    }
    await notification.errorAlert({})
    expect(lastOptions().titleText).toBe(payload)
  })

  it('move a string title or html that got past the type to titleText and text', async () => {
    const { errorAlert } = await import('./notification')
    await errorAlert({ title: payload, html: payload, footer: payload } as unknown as Parameters<typeof errorAlert>[0])
    const options = lastOptions()
    expectNoHtmlString(options)
    expect(options.titleText).toBe(payload)
    expect(options.text).toBe(payload)
  })

  it('drop what got past the type and would still be parsed as markup', async () => {
    const { errorAlert } = await import('./notification')
    const stringish = { toString: () => payload }
    await errorAlert({
      title: stringish,
      html: stringish,
      footer: stringish,
      progressSteps: [payload],
      inputOptions: { a: payload },
    } as unknown as Parameters<typeof errorAlert>[0])
    const options = lastOptions()
    for (const key of ['title', 'html', 'footer', 'progressSteps', 'inputOptions']) {
      expect(options).not.toHaveProperty(key)
    }
  })

  it('keep the toasts plain text', async () => {
    const { toast, successToast, errorToast } = await import('./notification')
    for (const t of [toast, successToast, errorToast]) {
      await t.fire({ text: payload })
      const options = lastOptions()
      expectNoHtmlString(options)
      expect(options.text).toBe(payload)
    }
  })

  it('escape every HTML-significant character', async () => {
    const { escapeHtml } = await import('./notification')
    expect(escapeHtml(`<a href="x" title='y'>&</a>`)).toBe('&lt;a href=&quot;x&quot; title=&#39;y&#39;&gt;&amp;&lt;/a&gt;')
  })
})
