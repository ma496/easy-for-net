import { describe, expect, it } from 'vitest'
import type { AuditLogSettingsDto, EmailSettingsDto, FilesSettingsDto, SettingSource, GeneralSettingsDto } from '@/store/api/settings'
import {
  addExtensions,
  auditLogFormValues,
  auditLogSources,
  buildAuditLogUpdateValues,
  buildEmailUpdateValues,
  buildFilesUpdateValues,
  DENIED_EXTENSIONS,
  extensionProblemOf,
  filesFormValues,
  firstRejectedExtension,
  mergePendingExtensions,
  normalizeExtension,
  buildGeneralUpdateValues,
  emailFormValues,
  emailSources,
  hasOwnOverride,
  isValidPort,
  isValidRetentionDays,
  markerOf,
  ownSourceOf,
  generalFormValues,
  generalSources,
} from './settings-form'

const emailSettings = (sources: Partial<Record<keyof EmailSettingsDto, SettingSource>> = {}, isPasswordSet = true): EmailSettingsDto => ({
  smtpServer: { value: 'smtp.example.com', source: sources.smtpServer ?? 'default' },
  smtpPort: { value: 587, source: sources.smtpPort ?? 'default' },
  smtpUsername: { value: 'mailer', source: sources.smtpUsername ?? 'default' },
  smtpPassword: { isSet: isPasswordSet, source: sources.smtpPassword ?? 'default' },
  senderEmail: { value: 'no-reply@example.com', source: sources.senderEmail ?? 'default' },
  senderName: { value: 'Example', source: sources.senderName ?? 'default' },
})

const generalSettings = (source: SettingSource, value = false, signup: { value: boolean; source: SettingSource } = { value: false, source: 'default' }): GeneralSettingsDto => ({
  isEmailVerificationRequired: { value, source },
  isSignupEnabled: signup,
})

describe('ownSourceOf', () => {
  it('writes to the tenant inside a tenant and to the platform in none', () => {
    expect(ownSourceOf(true)).toBe('tenant')
    expect(ownSourceOf(false)).toBe('platform')
  })
})

describe('markerOf', () => {
  it.each([
    ['tenant', 'tenant', 'own'],
    ['platform', 'tenant', 'platform'],
    ['default', 'tenant', 'default'],
    ['platform', 'platform', 'own'],
    ['default', 'platform', 'default'],
  ] as const)('reads source %s seen from %s as %s', (source, ownSource, marker) => {
    expect(markerOf(source, ownSource)).toBe(marker)
  })
})

describe('hasOwnOverride', () => {
  it('is true only when a property comes from the scope being edited', () => {
    expect(hasOwnOverride(emailSources(emailSettings({ smtpPassword: 'tenant' })), 'tenant')).toBe(true)
    expect(hasOwnOverride(emailSources(emailSettings({ smtpServer: 'platform' })), 'tenant')).toBe(false)
    expect(hasOwnOverride(emailSources(emailSettings({ smtpServer: 'platform' })), 'platform')).toBe(true)
  })
})

describe('isValidPort', () => {
  it.each(['1', '587', '65535', ' 25 ', 2525])('accepts %s', (value) => {
    expect(isValidPort(value)).toBe(true)
  })

  it.each(['', '0', '65536', '25.5', '-1', 'abc', '1e3', 0, 70000, 25.5, null, undefined])('refuses %s', (value) => {
    expect(isValidPort(value)).toBe(false)
  })
})

describe('buildGeneralUpdateValues', () => {
  it('sends nothing when the flag is inherited and untouched', () => {
    const settings = generalSettings('platform')
    const values = generalFormValues(settings)

    expect(buildGeneralUpdateValues(settings, values, values, 'tenant')).toEqual({})
  })

  it('keeps an own override even when untouched, so saving does not drop it', () => {
    const settings = generalSettings('tenant', true)
    const values = generalFormValues(settings)

    expect(buildGeneralUpdateValues(settings, values, values, 'tenant')).toEqual({ isEmailVerificationRequired: true })
  })

  it('sends a changed inherited flag', () => {
    const settings = generalSettings('default')
    const initial = generalFormValues(settings)

    expect(buildGeneralUpdateValues(settings, initial, { ...initial, isEmailVerificationRequired: true }, 'platform')).toEqual({ isEmailVerificationRequired: true })
  })

  it('never sends the platform-only sign-up flag from a tenant, even when it differs', () => {
    const settings = generalSettings('tenant', true, { value: true, source: 'platform' })
    const initial = generalFormValues(settings)

    expect(buildGeneralUpdateValues(settings, initial, { ...initial, isSignupEnabled: false }, 'tenant')).toEqual({ isEmailVerificationRequired: true })
  })

  it('sends a changed sign-up flag in platform scope', () => {
    const settings = generalSettings('default')
    const initial = generalFormValues(settings)

    expect(buildGeneralUpdateValues(settings, initial, { ...initial, isSignupEnabled: true }, 'platform')).toEqual({ isSignupEnabled: true })
  })

  it('keeps the platform own sign-up override when untouched', () => {
    const settings = generalSettings('default', false, { value: true, source: 'platform' })
    const values = generalFormValues(settings)

    expect(buildGeneralUpdateValues(settings, values, values, 'platform')).toEqual({ isSignupEnabled: true })
  })
})

describe('generalSources', () => {
  it('counts the sign-up flag in platform scope only', () => {
    const settings = generalSettings('default', false, { value: true, source: 'platform' })

    expect(generalSources(settings, 'platform')).toEqual(['default', 'platform'])
    expect(generalSources(settings, 'tenant')).toEqual(['default'])
    expect(hasOwnOverride(generalSources(settings, 'platform'), 'platform')).toBe(true)
  })
})

describe('buildEmailUpdateValues', () => {
  it('omits an untouched password, so the stored one is kept rather than sent as empty or null', () => {
    const settings = emailSettings({ smtpServer: 'tenant', smtpPassword: 'tenant' })
    const initial = emailFormValues(settings)
    const values = buildEmailUpdateValues(settings, initial, initial, 'tenant')

    expect(values).not.toHaveProperty('smtpPassword')
    expect(Object.values(values)).not.toContain(null)
  })

  it('sends the password when one was typed', () => {
    const settings = emailSettings()
    const initial = emailFormValues(settings)

    expect(buildEmailUpdateValues(settings, initial, { ...initial, smtpPassword: 's3cret' }, 'tenant')).toEqual({ smtpPassword: 's3cret' })
  })

  it('sends an empty password when Clear was pressed, whatever the field holds', () => {
    const settings = emailSettings({ smtpPassword: 'tenant' })
    const initial = emailFormValues(settings)

    expect(buildEmailUpdateValues(settings, initial, { ...initial, smtpPassword: 'ignored', smtpPasswordCleared: true }, 'tenant')).toEqual({ smtpPassword: '' })
  })

  it('sends own overrides and changed properties, and leaves untouched inherited ones out', () => {
    const settings = emailSettings({ smtpServer: 'tenant', smtpUsername: 'platform', senderName: 'default' })
    const initial = emailFormValues(settings)
    const current = { ...initial, senderName: 'Changed' }

    expect(buildEmailUpdateValues(settings, initial, current, 'tenant')).toEqual({ smtpServer: 'smtp.example.com', senderName: 'Changed' })
  })

  it('sends the port as a number', () => {
    const settings = emailSettings()
    const initial = emailFormValues(settings)

    expect(buildEmailUpdateValues(settings, initial, { ...initial, smtpPort: ' 2525 ' }, 'platform')).toEqual({ smtpPort: 2525 })
  })

  it('reads a port the number input handed over as a number, and leaves an unchanged one out', () => {
    const settings = emailSettings()
    const initial = emailFormValues(settings)

    expect(buildEmailUpdateValues(settings, initial, { ...initial, smtpPort: 2525 }, 'tenant')).toEqual({ smtpPort: 2525 })
    expect(buildEmailUpdateValues(settings, initial, { ...initial, smtpPort: 587 }, 'tenant')).toEqual({})
  })

  it('treats the platform as the own layer in platform scope', () => {
    const settings = emailSettings({ senderEmail: 'platform' })
    const initial = emailFormValues(settings)

    expect(buildEmailUpdateValues(settings, initial, initial, 'platform')).toEqual({ senderEmail: 'no-reply@example.com' })
    expect(buildEmailUpdateValues(settings, initial, initial, 'tenant')).toEqual({})
  })

  it('starts the password field empty and uncleared whatever is stored', () => {
    const values = emailFormValues(emailSettings({ smtpPassword: 'tenant' }, true))

    expect(values.smtpPassword).toBe('')
    expect(values.smtpPasswordCleared).toBe(false)
    expect(values.smtpPort).toBe('587')
  })
})

const filesSettings = (value: string[], source: SettingSource = 'default'): FilesSettingsDto => ({ allowedExtensions: { value, source } })

describe('normalizeExtension', () => {
  it.each([
    ['pdf', 'pdf'],
    ['  PDF ', 'pdf'],
    ['.png', 'png'],
    ['..Docx', 'docx'],
    ['.', ''],
  ])('reads %j as %j', (entry, extension) => {
    expect(normalizeExtension(entry)).toBe(extension)
  })
})

describe('DENIED_EXTENSIONS', () => {
  it('holds exactly the API deny list', () => {
    expect([...DENIED_EXTENSIONS].sort()).toEqual(
      ['html', 'htm', 'xhtml', 'shtml', 'svg', 'svgz', 'xml', 'xsl', 'js', 'mjs', 'css', 'swf', 'xht', 'xhtm', 'shtm', 'mht', 'mhtml', 'xslt', 'cjs', 'exe', 'dll', 'bat', 'cmd', 'ps1', 'sh', 'msi', 'jar', 'php', 'phtml', 'asp', 'aspx', 'com', 'scr', 'pif', 'hta', 'vbs', 'vbe', 'jse', 'wsf', 'wsh', 'lnk', 'reg', 'cpl', 'msp'].sort(),
    )
  })
})

describe('extensionProblemOf', () => {
  it.each(['png', 'mp4', '7z', 'a'.repeat(16)])('accepts %s', (extension) => {
    expect(extensionProblemOf(extension)).toBeNull()
  })

  it.each(['', 'tar.gz', 'p f', 'PNG', 'pdf!', 'é', 'a'.repeat(17)])('refuses %j as invalid', (extension) => {
    expect(extensionProblemOf(extension)).toBe('invalid')
  })

  it.each(['html', 'svg', 'js', 'exe', 'aspx'])('refuses %s as denied', (extension) => {
    expect(extensionProblemOf(extension)).toBe('denied')
  })
})

describe('addExtensions', () => {
  it('normalises and appends in the order typed', () => {
    expect(addExtensions(['pdf'], '.PNG')).toEqual({ extensions: ['pdf', 'png'], rejected: [], remainder: '' })
  })

  it('skips an entry already listed, or repeated in the same text, without complaint', () => {
    expect(addExtensions(['pdf'], 'PDF, png, .png')).toEqual({ extensions: ['pdf', 'png'], rejected: [], remainder: '' })
  })

  it('refuses a denied entry and keeps it in the input', () => {
    expect(addExtensions([], '.HTML')).toEqual({ extensions: [], rejected: [{ entry: '.HTML', extension: 'html', problem: 'denied' }], remainder: '.HTML' })
  })

  it('refuses an invalid entry and keeps it in the input', () => {
    expect(addExtensions(['pdf'], 'p@f')).toEqual({ extensions: ['pdf'], rejected: [{ entry: 'p@f', extension: 'p@f', problem: 'invalid' }], remainder: 'p@f' })
  })

  it('adds the valid entries of a mixed paste and keeps only the refused ones', () => {
    const result = addExtensions(['pdf'], ' docx;svg  mp4,\nx_y , pdf,,')

    expect(result.extensions).toEqual(['pdf', 'docx', 'mp4'])
    expect(result.rejected.map(({ extension, problem }) => [extension, problem])).toEqual([
      ['svg', 'denied'],
      ['x_y', 'invalid'],
    ])
    expect(result.remainder).toBe('svg, x_y')
  })

  it('does nothing for blank text or dots alone', () => {
    expect(addExtensions(['pdf'], '  , . ;')).toEqual({ extensions: ['pdf'], rejected: [], remainder: '' })
  })
})

describe('firstRejectedExtension', () => {
  it('passes a clean list and an empty one', () => {
    expect(firstRejectedExtension(['pdf', 'png'])).toBeNull()
    expect(firstRejectedExtension([])).toBeNull()
  })

  it('names the first entry the API would refuse', () => {
    expect(firstRejectedExtension(['pdf', 'Png', 'js'])).toEqual({ entry: 'Png', extension: 'Png', problem: 'invalid' })
    expect(firstRejectedExtension(['pdf', 'js'])).toEqual({ entry: 'js', extension: 'js', problem: 'denied' })
  })
})

describe('buildFilesUpdateValues', () => {
  it('sends nothing when the list is inherited and untouched', () => {
    const settings = filesSettings(['pdf'], 'platform')
    const values = filesFormValues(settings)

    expect(buildFilesUpdateValues(settings, values, values, 'tenant')).toEqual({})
  })

  it('keeps an own list even when untouched, so saving does not drop it', () => {
    const settings = filesSettings(['pdf'], 'tenant')
    const values = filesFormValues(settings)

    expect(buildFilesUpdateValues(settings, values, values, 'tenant')).toEqual({ allowedExtensions: ['pdf'] })
  })

  it('sends the whole edited list, an empty one included', () => {
    const settings = filesSettings(['pdf', 'png'])
    const initial = filesFormValues(settings)

    expect(buildFilesUpdateValues(settings, initial, { allowedExtensions: ['png', 'zip'], pendingExtensions: '' }, 'platform')).toEqual({ allowedExtensions: ['png', 'zip'] })
    expect(buildFilesUpdateValues(settings, initial, { allowedExtensions: [], pendingExtensions: '' }, 'platform')).toEqual({ allowedExtensions: [] })
  })

  it('never sends the add box text', () => {
    const settings = filesSettings(['pdf'])

    expect(buildFilesUpdateValues(settings, filesFormValues(settings), { allowedExtensions: ['pdf', 'png'], pendingExtensions: 'zip' }, 'platform')).toEqual({ allowedExtensions: ['pdf', 'png'] })
  })

  it('seeds the form with a copy and an empty add box, so editing it never touches the resolved setting', () => {
    const settings = filesSettings(['pdf'])
    const values = filesFormValues(settings)
    values.allowedExtensions.push('png')

    expect(values.pendingExtensions).toBe('')

    expect(settings.allowedExtensions.value).toEqual(['pdf'])
  })
})

describe('mergePendingExtensions', () => {
  it('keeps the list as it is when the add box is empty', () => {
    expect(mergePendingExtensions({ allowedExtensions: ['pdf'], pendingExtensions: '  ' })).toEqual({ ok: true, allowedExtensions: ['pdf'], rejected: [], remainder: '' })
  })

  it('adds what was left in the add box, normalised and without duplicates', () => {
    expect(mergePendingExtensions({ allowedExtensions: ['pdf'], pendingExtensions: '.ZIP, pdf mp4' })).toEqual({ ok: true, allowedExtensions: ['pdf', 'zip', 'mp4'], rejected: [], remainder: '' })
  })

  it('stops the save when any entry is refused, merging the valid ones and keeping only the refused text', () => {
    expect(mergePendingExtensions({ allowedExtensions: ['pdf'], pendingExtensions: 'zip, .SVG, a.b' })).toEqual({
      ok: false,
      allowedExtensions: ['pdf', 'zip'],
      rejected: [
        { entry: '.SVG', extension: 'svg', problem: 'denied' },
        { entry: 'a.b', extension: 'a.b', problem: 'invalid' },
      ],
      remainder: '.SVG, a.b',
    })
  })
})

const auditLogSettings = (retentionDays = 180, source: SettingSource = 'default'): AuditLogSettingsDto => ({ retentionDays: { value: retentionDays, source } })

describe('auditLogFormValues', () => {
  it('seeds the period as a number, the shape the number input hands back', () => {
    expect(auditLogFormValues(auditLogSettings(90))).toEqual({ retentionDays: 90 })
  })
})

describe('auditLogSources', () => {
  it('marks the card customized only when the period is set here', () => {
    expect(hasOwnOverride(auditLogSources(auditLogSettings(90, 'platform')), 'platform')).toBe(true)
    expect(hasOwnOverride(auditLogSources(auditLogSettings()), 'platform')).toBe(false)
  })
})

describe('isValidRetentionDays', () => {
  it.each([30, 180, 3650])('accepts %s', (value) => {
    expect(isValidRetentionDays(value)).toBe(true)
  })

  it.each(['' as const, 0, -30, 29, 3651, 90.5, NaN, null, undefined])('refuses %s', (value) => {
    expect(isValidRetentionDays(value)).toBe(false)
  })
})

describe('buildAuditLogUpdateValues', () => {
  it('sends nothing when the period is the default and untouched', () => {
    const settings = auditLogSettings()
    const values = auditLogFormValues(settings)

    expect(buildAuditLogUpdateValues(settings, values, values, 'platform')).toEqual({})
  })

  it('sends a changed period as a number', () => {
    const settings = auditLogSettings()

    expect(buildAuditLogUpdateValues(settings, auditLogFormValues(settings), { retentionDays: 90 }, 'platform')).toEqual({ retentionDays: 90 })
  })

  it('keeps an untouched period that is already set here', () => {
    const settings = auditLogSettings(90, 'platform')
    const values = auditLogFormValues(settings)

    expect(buildAuditLogUpdateValues(settings, values, values, 'platform')).toEqual({ retentionDays: 90 })
  })

  it('never sends an emptied period', () => {
    const settings = auditLogSettings(90, 'platform')

    expect(buildAuditLogUpdateValues(settings, auditLogFormValues(settings), { retentionDays: '' }, 'platform')).toEqual({})
  })
})
