import { humanizeKey } from '@/i18n'
import type { AuditFieldChange, AuditLogListDto, AuditValue } from '@/store/api/audit'
import { AuditAction } from '@/store/api/audit/enums'

/** The translator the helpers here word the log's codes with. */
export type Translate = (key: string, variables?: Record<string, string | number>) => string

/** The parts of an entry that say what it is about. */
type RecordParts = Pick<AuditLogListDto, 'entityType' | 'entityName' | 'changes'>

const SETTING_KIND = 'SettingValue'

/** The longest cell the export writes. Excel refuses one over 32,767 characters. */
export const EXPORT_CELL_MAX_LENGTH = 32_000

const camelCase = (code: string) => code.charAt(0).toLowerCase() + code.slice(1)

/** Words a code through its group's keys; one with no translation shows a readable form of its name. */
const word = (t: Translate, group: 'actions' | 'kinds' | 'reasons' | 'fields', code: string) => t(`page.auditLog.${group}.${camelCase(code)}`) || humanizeKey(code)

/** What happened, in words. */
export const actionText = (t: Translate, action: string) => word(t, 'actions', action)

/** The kind of a record, in words. */
export const kindText = (t: Translate, kind: string) => word(t, 'kinds', kind)

/** Why a sign-in was refused, in words. */
export const reasonText = (t: Translate, reason: string) => word(t, 'reasons', reason)

/** A recorded field's name, in words. */
export const fieldText = (t: Translate, field: string) => word(t, 'fields', field)

/** The badge colour of an action. The words carry the meaning, so it only helps scanning. */
export const actionVariant = (action: AuditAction): 'success' | 'primary' | 'danger' | 'warning' | 'secondary' => {
  switch (action) {
    case AuditAction.Created:
      return 'success'
    case AuditAction.Updated:
      return 'primary'
    case AuditAction.Deleted:
    case AuditAction.LockedOut:
      return 'danger'
    case AuditAction.SignInFailed:
      return 'warning'
    default:
      return 'secondary'
  }
}

/** What to call the record an entry is about: its name, else its kind, else that there is none. */
export const recordText = (t: Translate, { entityType, entityName, changes }: RecordParts): string => {
  if (!entityType) {
    return changes?.reason === 'unknownAccount' ? t('page.auditLog.unknownAccount') || 'Unknown account' : t('page.auditLog.noRecord') || 'No record'
  }
  if (!entityName) return kindText(t, entityType)
  if (entityType === SETTING_KIND) return t(`page.settings.${camelCase(entityName)}.title`) || entityName
  return entityName
}

/** The line under a record's name: its kind, unless the kind already stands in for the name. */
export const recordKindText = (t: Translate, { entityType, entityName }: RecordParts): string | undefined => (entityType && entityName ? kindText(t, entityType) : undefined)

/** Who acted. `isPerson` is false when nobody was signed in. */
export const actorText = (t: Translate, { actorWithheld, actorName }: Pick<AuditLogListDto, 'actorWithheld' | 'actorName'>): { text: string; isPerson: boolean } => {
  if (actorWithheld) return { text: t('page.auditLog.platformAdministrator') || 'Platform administrator', isPerson: true }
  if (actorName) return { text: actorName, isPerson: true }
  return { text: t('page.auditLog.notSignedIn') || 'Not signed in', isPerson: false }
}

/** The short account of an entry a list row has room for: the reason, or the first two changed fields and how many more. */
export const detailsText = (t: Translate, { changes }: Pick<AuditLogListDto, 'changes'>): string => {
  if (changes?.reason) return reasonText(t, changes.reason)
  const names = (changes?.fields ?? []).map((field) => fieldText(t, field.name))
  const shown = names.slice(0, 2).join(', ')
  return names.length > 2 ? `${shown} +${names.length - 2}` : shown
}

/** Which values of a field an action has: only the new ones, only the old ones, or both. */
export const changeSides = (action: AuditAction): 'new' | 'old' | 'both' => {
  switch (action) {
    case AuditAction.Created:
    case AuditAction.SignedUp:
    case AuditAction.SignedIn:
    case AuditAction.SignInTicketRedeemed:
    case AuditAction.TenantEntered:
      return 'new'
    case AuditAction.Deleted:
    case AuditAction.TenantLeft:
      return 'old'
    default:
      return 'both'
  }
}

/** A recorded value ready to show. `placeholder` marks words of ours that stand for no value, `json` a structure shown as code. */
export interface ValueText {
  text: string
  type: 'text' | 'placeholder' | 'json'
}

/** Words a recorded value. It is always shown as text, never as markup. */
export const valueText = (t: Translate, value: AuditValue | undefined): ValueText => {
  if (value === undefined || value === null) return { text: t('page.auditLog.notSet') || 'Not set', type: 'placeholder' }
  if (value === '' || (Array.isArray(value) && value.length === 0)) return { text: t('page.auditLog.emptyValue') || 'Empty', type: 'placeholder' }
  if (typeof value === 'boolean') return { text: value ? t('common.yes') || 'Yes' : t('common.no') || 'No', type: 'text' }
  if (Array.isArray(value)) return { text: value.map((item) => valueText(t, item).text).join(', '), type: 'text' }
  if (typeof value === 'object') return { text: JSON.stringify(value), type: 'json' }
  return { text: String(value), type: 'text' }
}

/** The note beside a value the log kept only the beginning of. */
export const cutText = (t: Translate) => t('page.auditLog.cut') || 'Long values are cut to their first 1,000 characters.'

/** Whether a field is recorded by its values, rather than withheld or as the names a set gained and lost. */
export const showsValues = ({ hidden, added, removed }: AuditFieldChange): boolean => !hidden && !added && !removed

/** One field of an entry on one line, for the export. */
const changeText = (t: Translate, action: AuditAction, field: AuditFieldChange): string => {
  const label = fieldText(t, field.name)
  if (field.hidden) return `${label}: ${t('page.auditLog.hiddenShort') || 'hidden'}`
  if (field.added || field.removed) {
    const parts = [
      field.added?.length && `${(t('page.auditLog.added') || 'Added').toLowerCase()} ${field.added.join(', ')}`,
      field.removed?.length && `${(t('page.auditLog.removed') || 'Removed').toLowerCase()} ${field.removed.join(', ')}`,
    ]
    return `${label}: ${parts.filter(Boolean).join(', ')}`
  }

  const sides = changeSides(action)
  const value = sides === 'both' ? `${valueText(t, field.old).text} → ${valueText(t, field.new).text}` : valueText(t, field[sides]).text
  return field.cut ? `${label}: ${value} (${cutText(t)})` : `${label}: ${value}`
}

/** Everything an entry says changed, in one cell of the export and never longer than a spreadsheet takes. */
export const changesText = (t: Translate, { action, changes }: Pick<AuditLogListDto, 'action' | 'changes'>): string => {
  const text = (changes?.fields ?? []).map((field) => changeText(t, action, field)).join('; ')
  return text.length > EXPORT_CELL_MAX_LENGTH ? `${text.slice(0, EXPORT_CELL_MAX_LENGTH - 1)}…` : text
}
