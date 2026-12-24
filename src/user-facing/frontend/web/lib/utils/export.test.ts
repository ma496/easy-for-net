import { afterEach, describe, expect, it, vi } from 'vitest'
import { exportData } from './export'

/** Exports the rows as CSV and answers the bytes of the file the browser is given to save. */
const csvBytes = async (rows: Record<string, unknown>[]): Promise<Uint8Array> => {
  let file: Blob | undefined
  vi.stubGlobal('document', { createElement: () => ({ click: () => undefined }) })
  vi.spyOn(URL, 'createObjectURL').mockImplementation((blob) => {
    file = blob as Blob
    return 'blob:csv'
  })
  vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined)
  exportData('csv', rows, 'Rows', 'rows')
  return new Uint8Array(await file!.arrayBuffer())
}

afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

describe('exportData to CSV', () => {
  it('begins with one UTF-8 byte-order mark, so that Excel reads other scripts', async () => {
    const bytes = await csvBytes([{ Name: 'بوب → 鲍勃' }])

    expect([...bytes.slice(0, 3)]).toEqual([0xef, 0xbb, 0xbf])
    // Decoding drops the first mark, so a second one would show here.
    expect(new TextDecoder().decode(bytes)).toBe('"Name"\r\n"بوب → 鲍勃"')
  })

  it.each(['=', '+', '-', '@', '\t', '\r'])('keeps a value beginning with %j from being read as a formula', async (start) => {
    const bytes = await csvBytes([{ Name: `${start}1+1` }])

    expect(new TextDecoder().decode(bytes)).toBe(`"Name"\r\n"'${start}1+1"`)
  })
})
