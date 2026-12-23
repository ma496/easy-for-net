import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { groupSkipped, showBulkResult } from './bulk-result'

const { toast, warning, texts } = vi.hoisted(() => ({
  toast: vi.fn(async (_options: Record<string, unknown>) => undefined),
  warning: vi.fn(async (_options: Record<string, unknown>) => undefined),
  texts: { value: {} as Record<string, string> },
}))

vi.mock('./notification', () => ({ successToast: { fire: toast }, warningAlert: warning, errorAlert: vi.fn() }))

vi.mock('@/i18n', async () => {
  const { translate, humanizeKey } = await import('@/i18n/translate')
  return { humanizeKey, getTranslation: () => ({ t: (key: string, variables?: Record<string, string | number>) => translate(texts.value, key, variables) }) }
})

/** The smallest stand-in for a DOM element: text is only ever set, never parsed. */
interface FakeElement {
  tagName: string
  style: Record<string, string>
  textContent: string
  children: FakeElement[]
  appendChild(child: FakeElement): void
}

const createElement = (tagName: string): FakeElement => {
  const children: FakeElement[] = []
  return { tagName, style: {}, textContent: '', children, appendChild: (child) => void children.push(child) }
}

const skip = (...codes: string[]) => codes.map((code, index) => ({ id: `id-${index}`, code }))

beforeEach(() => {
  toast.mockClear()
  warning.mockClear()
  texts.value = {}
  vi.stubGlobal('document', { createElement })
})

afterEach(() => {
  vi.unstubAllGlobals()
})

/** The warning last shown: its title, the summary line and one line per reason. */
const shownWarning = () => {
  const options = warning.mock.calls.at(-1)![0]
  const [summary, list] = (options.html as FakeElement).children
  return { title: options.titleText, summary: summary.textContent, reasons: list.children.map((item) => item.textContent) }
}

describe('groupSkipped', () => {
  it('has no group when nothing was skipped', () => {
    expect(groupSkipped([])).toEqual([])
  })

  it('counts each code, the most frequent first', () => {
    expect(groupSkipped(skip('a', 'b', 'b', 'c', 'b', 'c'))).toEqual([
      { code: 'b', count: 3 },
      { code: 'c', count: 2 },
      { code: 'a', count: 1 },
    ])
  })

  it('keeps the order of arrival between equal counts', () => {
    expect(groupSkipped(skip('z', 'a')).map((group) => group.code)).toEqual(['z', 'a'])
  })
})

describe('showBulkResult', () => {
  it('shows only a toast when every row changed', async () => {
    await showBulkResult({ succeeded: 3, skipped: [], successText: 'Deleted: 3' })

    expect(toast).toHaveBeenCalledWith({ text: 'Deleted: 3' })
    expect(warning).not.toHaveBeenCalled()
  })

  it('says how many changed and why the rest did not when some were skipped', async () => {
    texts.value = { 'error.server.shared': 'It is shared' }
    await showBulkResult({ succeeded: 2, skipped: skip('recordNotFound', 'shared', 'shared'), successText: 'Deleted: 2' })

    expect(toast).not.toHaveBeenCalled()
    expect(shownWarning()).toEqual({ title: 'Deleted: 2', summary: 'Skipped: 3', reasons: ['It is shared (2)', 'Record not found (1)'] })
  })

  it('says nothing changed when every row was skipped', async () => {
    await showBulkResult({ succeeded: 0, skipped: skip('shared'), successText: 'Deleted: 0' })

    expect(toast).not.toHaveBeenCalled()
    expect(shownWarning().title).toBe('Nothing was changed')
  })

  it('runs onClose when the warning closes', async () => {
    const onClose = vi.fn()
    await showBulkResult({ succeeded: 0, skipped: skip('shared'), successText: '', onClose })

    expect(warning.mock.calls.at(-1)![0].didClose).toBe(onClose)
  })

  it('shows a reason carrying markup as its own text', async () => {
    const payload = '<img src=x onerror=alert(1)>'
    texts.value = { 'error.server.shared': payload }
    await showBulkResult({ succeeded: 0, skipped: skip('shared'), successText: '' })

    expect(shownWarning().reasons).toEqual([`${payload} (1)`])
  })
})
