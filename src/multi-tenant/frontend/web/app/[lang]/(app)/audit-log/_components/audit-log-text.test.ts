import { readFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import { describe, expect, it, vi } from 'vitest'
import type { AuditFieldChange, AuditLogListDto } from '@/store/api/audit'
import { AuditAction } from '@/store/api/audit/enums'
import { translate } from '@/i18n/translate'
import { auditActions, auditKinds } from './audit-log-filters'
import { EXPORT_CELL_MAX_LENGTH, actionText, actorText, changeSides, changesText, detailsText, fieldText, reasonText, recordKindText, recordText, showsValues, valueText } from './audit-log-text'

vi.mock('@/i18n', () => import('@/i18n/translate'))

/** The API's shipped English, flattened as it serves it. */
const flatten = (node: object, prefix = ''): [string, string][] =>
  Object.entries(node).flatMap(([name, value]) => (typeof value === 'object' ? flatten(value, `${prefix}${name}.`) : [[`${prefix}${name}`, value]]))
const resourceFile = new URL('../../../../../../../backend/Source/Features/Localization/Core/Resources/en.json', import.meta.url)
const english: Record<string, string> = Object.fromEntries(flatten(JSON.parse(readFileSync(fileURLToPath(resourceFile), 'utf8'))))

const t = (key: string, variables?: Record<string, string | number>) => translate(english, key, variables)

const changes = (...fields: AuditFieldChange[]) => ({ fields })
const user = { entityType: 'User', entityName: 'bob', changes: null }

describe('the shipped wording', () => {
  it.each(auditActions)('words the action %s', (action) => {
    expect(english).toHaveProperty([`page.auditLog.actions.${action.charAt(0).toLowerCase()}${action.slice(1)}`])
  })

  it.each(auditKinds(false))('words the kind %s', (kind) => {
    expect(english).toHaveProperty([`page.auditLog.kinds.${kind.charAt(0).toLowerCase()}${kind.slice(1)}`])
  })
})

describe('a code with no translation', () => {
  it('shows a readable form of its name', () => {
    expect(fieldText(t, 'ogImageWidth')).toBe('Og image width')
    expect(actionText(t, 'ArchivedForever')).toBe('Archived forever')
    expect(reasonText(t, 'tooManyDevices')).toBe('Too many devices')
  })

  it('stays readable when the API served no texts at all', () => {
    expect(fieldText(() => '', 'firstName')).toBe('First name')
    expect(actionText(() => '', 'SignInFailed')).toBe('Sign in failed')
  })
})

describe('recordText', () => {
  it('names the record, with its kind under it', () => {
    expect(recordText(t, user)).toBe('bob')
    expect(recordKindText(t, user)).toBe('User')
  })

  it("shows a setting by its card's title, and one it does not know by its stored name", () => {
    expect(recordText(t, { ...user, entityType: 'SettingValue', entityName: 'AuditLog' })).toBe('Audit log')
    expect(recordText(t, { ...user, entityType: 'SettingValue', entityName: 'Billing' })).toBe('Billing')
  })

  it('lets the kind stand for a record with no name, once', () => {
    const languages = { entityType: 'LanguageSetting', entityName: null, changes: null }

    expect(recordText(t, languages)).toBe('Language settings')
    expect(recordKindText(t, languages)).toBeUndefined()
  })

  it('tells an unknown account from no record at all', () => {
    const none = { entityType: null, entityName: null }

    expect(recordText(t, { ...none, changes: { fields: [], reason: 'unknownAccount' } })).toBe('Unknown account')
    expect(recordText(t, { ...none, changes: { fields: [], reason: 'wrongPassword' } })).toBe('No record')
    expect(recordText(t, { ...none, changes: null })).toBe('No record')
  })
})

describe('actorText', () => {
  it('names the person who acted', () => {
    expect(actorText(t, { actorWithheld: false, actorName: 'alice' })).toEqual({ text: 'alice', isPerson: true })
  })

  it('calls a withheld actor a platform administrator', () => {
    expect(actorText(t, { actorWithheld: true, actorName: null })).toEqual({ text: 'Platform administrator', isPerson: true })
  })

  it('says when nobody was signed in', () => {
    expect(actorText(t, { actorWithheld: false, actorName: null })).toEqual({ text: 'Not signed in', isPerson: false })
  })
})

describe('detailsText', () => {
  it('gives the reason of a refused sign-in', () => {
    expect(detailsText(t, { changes: { fields: [], reason: 'wrongPassword' } })).toBe('Wrong password')
  })

  it('names two changed fields and counts the rest', () => {
    const fields = ['email', 'firstName', 'lastName', 'isActive'].map((name) => ({ name }))

    expect(detailsText(t, { changes: { fields: fields.slice(0, 2) } })).toBe('Email, First name')
    expect(detailsText(t, { changes: { fields } })).toBe('Email, First name +2')
  })

  it('has nothing to say about an entry with no changes', () => {
    expect(detailsText(t, { changes: null })).toBe('')
  })
})

describe('valueText', () => {
  it.each([
    [undefined, 'Not set', 'placeholder'],
    [null, 'Not set', 'placeholder'],
    ['', 'Empty', 'placeholder'],
    [[], 'Empty', 'placeholder'],
    [true, 'Yes', 'text'],
    [false, 'No', 'text'],
    [0, '0', 'text'],
    [1025, '1025', 'text'],
    [['pdf', 'docx'], 'pdf, docx', 'text'],
    [{ a: 1 }, '{"a":1}', 'json'],
    ['<b>bold</b>', '<b>bold</b>', 'text'],
  ])('shows %j as %s', (value, text, type) => {
    expect(valueText(t, value)).toEqual({ text, type })
  })
})

describe('changesText', () => {
  const text = (action: AuditAction, ...fields: AuditFieldChange[]) => changesText(t, { action, changes: changes(...fields) })

  it('gives the old and the new value of a changed field', () => {
    expect(text(AuditAction.Updated, { name: 'email', old: 'a@x.com', new: 'b@x.com' })).toBe('Email: a@x.com → b@x.com')
    expect(text(AuditAction.Updated, { name: 'image', new: 'x' })).toBe('Picture: Not set → x')
  })

  it('gives only the new values of a created record, and only the old ones of a deleted one', () => {
    expect(text(AuditAction.Created, { name: 'username', new: 'bob' }, { name: 'isActive', new: true })).toBe('Username: bob; Active: Yes')
    expect(text(AuditAction.Deleted, { name: 'username', old: 'bob' })).toBe('Username: bob')
  })

  it('says a hidden value is hidden', () => {
    expect(text(AuditAction.Updated, { name: 'passwordHash', hidden: true })).toBe('Password: hidden')
  })

  it('says a cut value is cut, without saying which side', () => {
    expect(text(AuditAction.Updated, { name: 'description', old: 'short', new: 'long', cut: true })).toBe('Description: short → long (Long values are cut to their first 1,000 characters.)')
  })

  it('lists the names a set gained and lost', () => {
    expect(text(AuditAction.Updated, { name: 'roles', added: ['Editor', 'Author'], removed: ['Viewer'] })).toBe('Roles: added Editor, Author, removed Viewer')
    expect(text(AuditAction.Updated, { name: 'roles', removed: ['Viewer'] })).toBe('Roles: removed Viewer')
  })

  it('never writes more than a spreadsheet cell holds', () => {
    const long = Array.from({ length: 50 }, (_, index) => ({ name: `field${index}`, new: 'x'.repeat(1000) }))

    expect(text(AuditAction.Created, ...long)).toHaveLength(EXPORT_CELL_MAX_LENGTH)
  })

  it('is empty for an entry with no changes', () => {
    expect(changesText(t, { action: AuditAction.SignedOut, changes: null } satisfies Pick<AuditLogListDto, 'action' | 'changes'>)).toBe('')
  })
})

describe('showsValues', () => {
  it('is true of a field recorded by its values, a missing one included', () => {
    expect(showsValues({ name: 'email', old: 'a', new: 'b' })).toBe(true)
    expect(showsValues({ name: 'image' })).toBe(true)
  })

  it('is false of a hidden field and of a set of names, which have no before and after', () => {
    expect(showsValues({ name: 'passwordHash', hidden: true })).toBe(false)
    expect(showsValues({ name: 'roles', added: ['Editor'] })).toBe(false)
    expect(showsValues({ name: 'roles', removed: ['Viewer'] })).toBe(false)
  })
})

describe('changeSides', () => {
  it.each([AuditAction.Created, AuditAction.SignedUp, AuditAction.SignedIn, AuditAction.SignInTicketRedeemed, AuditAction.TenantEntered])('reads the new values of %s', (action) => {
    expect(changeSides(action)).toBe('new')
  })

  it.each([AuditAction.Deleted, AuditAction.TenantLeft])('reads the old values of %s', (action) => {
    expect(changeSides(action)).toBe('old')
  })

  it('reads both for a change', () => {
    expect(changeSides(AuditAction.Updated)).toBe('both')
    expect(changeSides(AuditAction.EmailChangeConfirmed)).toBe('both')
  })
})
