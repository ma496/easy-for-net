import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { holdDocumentTitle } from './hold-document-title'

/** A document whose title reads back as a browser's does, and an observer told of every write. */
let writes: number
let stored: string
let notify: (() => void) | null

const page = {
  head: {},
  get title() {
    return stored.replace(/[\t\n\f\r ]+/g, ' ').trim()
  },
  set title(value: string) {
    stored = value
    writes++
    pending = true
  },
}
let pending: boolean

/** Runs the observer until nothing is left to report, failing instead of hanging when it never settles. */
const settle = () => {
  for (let round = 0; pending && notify; round++) {
    if (round > 10) throw new Error('the title is rewritten without end')
    pending = false
    notify()
  }
}

beforeEach(() => {
  writes = 0
  stored = 'Users | Acme'
  notify = null
  pending = false
  vi.stubGlobal('document', page)
  vi.stubGlobal(
    'MutationObserver',
    class {
      constructor(private readonly callback: () => void) {}
      observe() {
        notify = this.callback
      }
      disconnect() {
        notify = null
      }
    },
  )
})

afterEach(() => vi.unstubAllGlobals())

describe('holdDocumentTitle', () => {
  it('shows the title and restores the previous one', () => {
    const release = holdDocumentTitle('Something went wrong | Acme')
    settle()
    expect(page.title).toBe('Something went wrong | Acme')
    release()
    expect(page.title).toBe('Users | Acme')
  })

  it('puts the title back when the page writes its own later, and restores that one', () => {
    const release = holdDocumentTitle('Something went wrong | Acme')
    settle()
    page.title = 'Roles | Acme'
    settle()
    expect(page.title).toBe('Something went wrong | Acme')
    release()
    expect(page.title).toBe('Roles | Acme')
  })

  it.each(['Something went wrong | Acme  Ltd', 'Something went\nwrong | Acme ', ' \t'])('settles on a title the browser reads back differently: %j', (title) => {
    const release = holdDocumentTitle(title)
    settle()
    expect(writes).toBe(1)
    page.title = 'Roles | Acme'
    settle()
    expect(writes).toBe(3)
    release()
    expect(page.title).toBe('Roles | Acme')
  })
})
