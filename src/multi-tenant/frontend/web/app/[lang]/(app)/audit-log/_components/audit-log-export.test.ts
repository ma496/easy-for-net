import { afterEach, describe, expect, it, vi } from 'vitest'
import type { AuditLogListDto } from '@/store/api/audit'
import { AuditAction } from '@/store/api/audit/enums'
import { exportData } from '@/lib/utils/export'
import { isExportCapped, toExportRow } from './audit-log-export'

vi.mock('@/i18n', () => import('@/i18n/translate'))

/** No text is served, so every call shows its English default. */
const t = () => ''

const entry = (overrides: Partial<AuditLogListDto> = {}): AuditLogListDto => ({
  id: 'entry-1',
  createdAt: '2026-12-25T10:30:05Z',
  action: AuditAction.Updated,
  entityType: 'User',
  entityId: 'user-1',
  entityName: 'bob',
  changes: { fields: [{ name: 'email', old: 'a@x.com', new: 'b@x.com' }] },
  actorId: 'user-2',
  actorName: 'alice',
  ipAddress: '203.0.113.7',
  userAgent: 'Mozilla/5.0',
  actorWithheld: false,
  ...overrides,
})

afterEach(() => {
  vi.unstubAllEnvs()
  vi.unstubAllGlobals()
})

describe('toExportRow', () => {
  it('writes one worded row, the time with its offset', () => {
    vi.stubEnv('TZ', 'Asia/Karachi')

    expect(toExportRow(t, entry())).toEqual({
      Date: '2026-12-25 15:30:05 +05:00',
      Action: 'Updated',
      'Kind of record': 'User',
      Record: 'bob',
      'Record ID': 'user-1',
      'Done by': 'alice',
      Reason: '',
      Changes: 'Email: a@x.com → b@x.com',
      'IP address': '203.0.113.7',
      Browser: 'Mozilla/5.0',
    })
  })

  it('says a withheld actor is a platform administrator, and nothing of where from', () => {
    const row = toExportRow(t, entry({ actorWithheld: true, actorId: null, actorName: null, ipAddress: null, userAgent: null }))

    expect(row).toMatchObject({ 'Done by': 'Platform administrator', 'IP address': '', Browser: '' })
  })

  it('translates every header', () => {
    const headers = Object.keys(toExportRow((key) => key, entry()))

    expect(headers).toHaveLength(10)
    expect(headers.filter((header) => !/^(table|page\.auditLog)\.columns\./.test(header))).toEqual([])
  })

  it('gives a refused sign-in its reason and no kind or id', () => {
    const row = toExportRow(
      t,
      entry({ action: AuditAction.SignInFailed, entityType: null, entityId: null, entityName: null, changes: { fields: [], reason: 'unknownAccount' }, actorId: null, actorName: null }),
    )

    expect(row).toMatchObject({ Record: 'Unknown account', 'Kind of record': '', 'Record ID': '', 'Done by': 'Not signed in', Reason: 'Unknown account', Changes: '' })
  })
})

describe('the exported file', () => {
  it.each(['=', '+', '-', '@'])('never lets a value beginning with %s become a formula', async (start) => {
    let file: Blob | undefined
    vi.stubGlobal('document', { createElement: () => ({ click: () => undefined }) })
    vi.spyOn(URL, 'createObjectURL').mockImplementation((blob) => {
      file = blob as Blob
      return 'blob:csv'
    })
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined)

    const formula = `${start}HYPERLINK("http://x")`
    exportData('csv', [toExportRow(t, entry({ entityName: formula, actorName: formula, userAgent: formula }))], 'Audit log', 'audit-log')

    const csv = await file!.text()
    expect(csv.split(`"'${start}HYPERLINK(`)).toHaveLength(4)
    expect(csv).not.toContain(`"${start}`)
  })
})

describe('isExportCapped', () => {
  it('is true only when more entries match than were sent', () => {
    expect(isExportCapped({ items: [entry()], total: 2 })).toBe(true)
    expect(isExportCapped({ items: [entry()], total: 1 })).toBe(false)
    expect(isExportCapped({ items: [], total: 0 })).toBe(false)
  })
})
