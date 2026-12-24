import { BaseDto, ListDto, ListRequestDto, RequestBase } from '@/store/api'
import { AuditAction } from '../enums'

/** Any JSON value a recorded field may hold. */
export type AuditValue = string | number | boolean | null | AuditValue[] | { [key: string]: AuditValue }

/** One recorded field of an entry. A member that does not apply is absent. */
export interface AuditFieldChange {
  /** The field's camelCase name. */
  name: string
  old?: AuditValue
  new?: AuditValue
  /** For a field that is a set of names, the names it gained. */
  added?: string[]
  /** For a field that is a set of names, the names it lost. */
  removed?: string[]
  /** The value is withheld: the entry says only that the field changed or was set. */
  hidden?: boolean
  /** A value was too long and only its beginning was kept; which side it was is not said. */
  cut?: boolean
}

/** What an entry says changed, and for a failed sign-in why it was refused, as a code. */
export interface AuditChanges {
  fields: AuditFieldChange[]
  reason?: string
}

/** One entry of the audit log. Kinds, actions, fields and reasons are codes the screen words. */
export interface AuditLogListDto extends BaseDto<string> {
  createdAt: string
  action: AuditAction
  entityType: string | null
  entityId: string | null
  entityName: string | null
  changes: AuditChanges | null
  /** The account that acted; `null` when nobody was signed in, or it is withheld. */
  actorId: string | null
  actorName: string | null
  ipAddress: string | null
  userAgent: string | null
  /** The actor is a platform account, which a tenant's log does not identify: who it was and where from are left out. */
  actorWithheld: boolean
}

/** Request parameters for the audit log list: the standard list options, a date range and exact filters. */
export interface AuditLogListRequest extends ListRequestDto<string>, RequestBase {
  /** The first moment to include, as a UTC ISO text. */
  from?: string
  /** The moment to stop before, as a UTC ISO text. */
  to?: string
  action?: AuditAction
  entityType?: string
  entityId?: string
  actorId?: string
}

/** A page of audit log entries and how many match in all, an export cut at its cap included. */
export interface AuditLogListResponse extends ListDto<AuditLogListDto> {}
