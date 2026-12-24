import { afterEach, describe, expect, it, vi } from 'vitest'
import { AuditAction } from '@/store/api/audit/enums'
import { auditKinds, auditLogHref, dayRangeToUtc, formatDay, parseDay, readAction, readActorId, readDay, readEntityId, readEntityType } from './audit-log-filters'

const id = '6f5c1f1e-0000-4000-8000-00000000000a'

/** Reads dates as a browser in this time zone would. */
const inTimeZone = (timeZone: string) => {
  vi.stubEnv('TZ', timeZone)
  expect(new Intl.DateTimeFormat().resolvedOptions().timeZone).toBe(timeZone)
}

afterEach(() => {
  vi.unstubAllEnvs()
})

describe('dayRangeToUtc', () => {
  it('runs from the start of the first local day to the start of the day after the last', () => {
    inTimeZone('Asia/Karachi')

    expect(dayRangeToUtc('2026-12-01', '2026-12-03')).toEqual({ from: '2026-11-30T19:00:00.000Z', to: '2026-12-03T19:00:00.000Z' })
  })

  it('covers the 23 hours of the day the clocks go forward', () => {
    inTimeZone('America/New_York')

    expect(dayRangeToUtc('2026-03-08', '2026-03-08')).toEqual({ from: '2026-03-08T05:00:00.000Z', to: '2026-03-09T04:00:00.000Z' })
  })

  it('covers the 25 hours of the day the clocks go back', () => {
    inTimeZone('America/New_York')

    expect(dayRangeToUtc('2026-11-01', '2026-11-01')).toEqual({ from: '2026-11-01T04:00:00.000Z', to: '2026-11-02T05:00:00.000Z' })
  })

  it('takes a range with only its first day as that day', () => {
    inTimeZone('UTC')

    expect(dayRangeToUtc('2026-12-31', null)).toEqual({ from: '2026-12-31T00:00:00.000Z', to: '2027-01-01T00:00:00.000Z' })
  })

  it('is no range without its first day', () => {
    expect(dayRangeToUtc(null, null)).toEqual({})
    expect(dayRangeToUtc(null, '2026-12-31')).toEqual({})
  })
})

describe('a day in the URL', () => {
  it('names the same day west of Greenwich', () => {
    inTimeZone('America/Los_Angeles')

    expect(formatDay(parseDay('2026-12-25'))).toBe('2026-12-25')
    expect(parseDay('2026-12-25')?.getHours()).toBe(0)
  })

  it('is kept when it is one', () => {
    expect(readDay('2028-02-29')).toBe('2028-02-29')
  })

  it.each(['', 'yesterday', '2026-02-30', '2026-13-01', '2026-1-1', '25-12-2026', '2026-12-25T00:00:00Z'])('is dropped when it is %j', (text) => {
    expect(readDay(text)).toBeNull()
  })
})

describe('the other filters in the URL', () => {
  it('keeps an action the API knows and drops any other', () => {
    expect(readAction('SignInFailed')).toBe(AuditAction.SignInFailed)
    expect(readAction('signInFailed')).toBeNull()
    expect(readAction('Hacked')).toBeNull()
    expect(readAction('')).toBeNull()
  })

  it('keeps an actor that is a GUID and drops any other', () => {
    expect(readActorId(id)).toBe(id)
    expect(readActorId('bob')).toBeNull()
    expect(readActorId(`${id}0`)).toBeNull()
  })

  it('trims a record id and drops one longer than the API takes', () => {
    expect(readEntityId(` ${id} `)).toBe(id)
    expect(readEntityId('   ')).toBeNull()
    expect(readEntityId('x'.repeat(128))).toHaveLength(128)
    expect(readEntityId('x'.repeat(129))).toBeNull()
  })

  it('keeps a kind this screen does not know, which an entry may link to', () => {
    expect(readEntityType('Invoice')).toBe('Invoice')
    expect(readEntityType('x'.repeat(129))).toBeNull()
  })
})

describe('auditKinds', () => {
  it("offers a tenant only what its own log can hold", () => {
    expect(auditKinds(false)).toEqual(expect.arrayContaining(['User', 'Tenant', 'Edition', 'FeatureValue']))
    expect(auditKinds(true)).toEqual(expect.arrayContaining(['Tenant', 'TenantMembership']))
    expect(auditKinds(true).filter((kind) => ['Edition', 'FeatureValue'].includes(kind))).toEqual([])
  })
})

describe('auditLogHref', () => {
  it('names one record or one person and no other filter', () => {
    expect(auditLogHref({ entityType: 'User', entityId: id })).toBe(`/audit-log?entityType=User&entityId=${id}`)
    expect(auditLogHref({ actorId: id })).toBe(`/audit-log?actorId=${id}`)
  })

  it('escapes what the log holds', () => {
    expect(auditLogHref({ entityType: 'User', entityId: 'a&actorId=b' })).toBe('/audit-log?entityType=User&entityId=a%26actorId%3Db')
  })
})
