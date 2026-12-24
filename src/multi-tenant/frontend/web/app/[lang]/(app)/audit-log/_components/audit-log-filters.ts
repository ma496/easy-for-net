import { addDays, format, isValid, parse, startOfDay } from 'date-fns'
import { AuditAction } from '@/store/api/audit/enums'

/** Length limits of the API's own filters, past which it refuses the request. */
const ENTITY_TYPE_MAX_LENGTH = 128
export const ENTITY_ID_MAX_LENGTH = 128

/** Every kind of record the log holds, in the order the filter offers them. */
const KINDS = ['User', 'Role', 'LanguageSetting', 'LocalizationText', 'SettingValue', 'StoredFile', 'Tenant', 'TenantMembership', 'Edition', 'FeatureValue']

/** The kinds only the platform can change. A tenant's log does hold its own `Tenant` entry, from its sign-up. */
const PLATFORM_ONLY_KINDS = ['Edition', 'FeatureValue']

/** The kinds of record the filter offers in the acting scope. */
export const auditKinds = (isInTenant: boolean): string[] => (isInTenant ? KINDS.filter((kind) => !PLATFORM_ONLY_KINDS.includes(kind)) : KINDS)

/** The actions the filter offers, in the API's order. */
export const auditActions: AuditAction[] = Object.values(AuditAction)

/** The filters the panel edits, as the texts the URL holds; an empty text is no filter. */
export interface AuditLogFilters {
  /** The first day, as `yyyy-MM-dd` in the reader's own time zone. */
  from: string
  /** The last day, included. */
  to: string
  action: string
  entityType: string
  entityId: string
}

export const emptyAuditLogFilters: AuditLogFilters = { from: '', to: '', action: '', entityType: '', entityId: '' }

const DAY_FORMAT = 'yyyy-MM-dd'

/** Reads a day as local midnight. A UTC reading would name the day before to a reader west of Greenwich. */
export const parseDay = (text: string | null | undefined): Date | undefined => {
  if (!text || !/^\d{4}-\d{2}-\d{2}$/.test(text)) return undefined
  const day = parse(text, DAY_FORMAT, new Date(2000, 0, 1))
  return isValid(day) ? day : undefined
}

/** Writes a day as the URL holds it. */
export const formatDay = (day: Date | undefined): string => (day ? format(day, DAY_FORMAT) : '')

/** Reads a day from the URL, or nothing when it names none. */
export const readDay = (text: string): string | null => (parseDay(text) ? text : null)

/** Reads an action from the URL, or nothing when the API knows no such action and would refuse it. */
export const readAction = (text: string): AuditAction | null => auditActions.find((action) => action === text) ?? null

const readText = (text: string, maxLength: number): string | null => {
  const trimmed = text.trim()
  return trimmed && trimmed.length <= maxLength ? trimmed : null
}

/** Reads a kind of record from the URL. Any code is accepted: an entry may link to a kind this screen does not know yet. */
export const readEntityType = (text: string): string | null => readText(text, ENTITY_TYPE_MAX_LENGTH)

/** Reads a record's id from the URL. */
export const readEntityId = (text: string): string | null => readText(text, ENTITY_ID_MAX_LENGTH)

/** Reads an account's id from the URL, or nothing when it is no GUID and the API would refuse it. */
export const readActorId = (text: string): string | null => (/^[\da-f]{8}(-[\da-f]{4}){3}-[\da-f]{12}$/i.test(text) ? text : null)

/**
 * The moments a range of local days covers, as the API takes them: from the start of the first day until
 * the start of the day after the last. The days are counted on the calendar, so one the clocks change on
 * is covered whole. A range with only its first day is that one day, and one without it is no range.
 */
export const dayRangeToUtc = (from: string | null, to: string | null): { from?: string; to?: string } => {
  const first = parseDay(from)
  if (!first) return {}
  const last = parseDay(to) ?? first
  return { from: startOfDay(first).toISOString(), to: startOfDay(addDays(last, 1)).toISOString() }
}

/** The log narrowed to one record or one person, and nothing else. */
export const auditLogHref = (filter: { entityType: string; entityId: string } | { actorId: string }): string => `/audit-log?${new URLSearchParams(filter)}`
