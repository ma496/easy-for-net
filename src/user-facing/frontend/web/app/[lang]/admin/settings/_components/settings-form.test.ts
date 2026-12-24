import { describe, expect, it } from 'vitest'
import type { AuditLogSettingsDto, EmailSettingsDto, FilesSettingsDto, SettingSource, GeneralSettingsDto, SeoSettingsDto } from '@/store/api/settings'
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
  buildSeoUpdateValues,
  emailFormValues,
  emailSources,
  hasOwnOverride,
  isValidPort,
  isValidRetentionDays,
  isValidSiteUrl,
  isValidTitleTemplate,
  markerOf,
  generalFormValues,
  generalSources,
  seoFormValues,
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

const seoSettings = (sources: Partial<Record<keyof SeoSettingsDto, SettingSource>> = {}): SeoSettingsDto => ({
  siteName: { value: 'Example', source: sources.siteName ?? 'default' },
  titleTemplate: { value: '%s | Example', source: sources.titleTemplate ?? 'default' },
  defaultDescription: { value: '', source: sources.defaultDescription ?? 'default' },
  defaultOgImageFileId: { value: '', source: sources.defaultOgImageFileId ?? 'default' },
  twitterSite: { value: '', source: sources.twitterSite ?? 'default' },
  siteUrl: { value: 'https://www.example.com', source: sources.siteUrl ?? 'default' },
  allowIndexing: { value: true, source: sources.allowIndexing ?? 'default' },
  robotsExtra: { value: '', source: sources.robotsExtra ?? 'default' },
})

describe('markerOf', () => {
  it('reads the site override as set here and the default as the default', () => {
    expect(markerOf('override')).toBe('own')
    expect(markerOf('default')).toBe('default')
  })
})

describe('hasOwnOverride', () => {
  it('is true only when a property is set here', () => {
    expect(hasOwnOverride(emailSources(emailSettings({ smtpPassword: 'override' })))).toBe(true)
    expect(hasOwnOverride(emailSources(emailSettings()))).toBe(false)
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
  it('sends nothing when every flag is the default and untouched', () => {
    const settings = generalSettings('default')
    const values = generalFormValues(settings)

    expect(buildGeneralUpdateValues(settings, values, values)).toEqual({})
  })

  it('keeps an own override even when untouched, so saving does not drop it', () => {
    const settings = generalSettings('override', true)
    const values = generalFormValues(settings)

    expect(buildGeneralUpdateValues(settings, values, values)).toEqual({ isEmailVerificationRequired: true })
  })

  it('sends a changed flag', () => {
    const settings = generalSettings('default')
    const initial = generalFormValues(settings)

    expect(buildGeneralUpdateValues(settings, initial, { ...initial, isSignupEnabled: true })).toEqual({ isSignupEnabled: true })
  })
})

describe('generalSources', () => {
  it('counts both flags', () => {
    const settings = generalSettings('default', false, { value: true, source: 'override' })

    expect(generalSources(settings)).toEqual(['default', 'override'])
    expect(hasOwnOverride(generalSources(settings))).toBe(true)
  })
})

describe('buildEmailUpdateValues', () => {
  it('omits an untouched password, so the stored one is kept rather than sent as empty or null', () => {
    const settings = emailSettings({ smtpServer: 'override', smtpPassword: 'override' })
    const initial = emailFormValues(settings)
    const values = buildEmailUpdateValues(settings, initial, initial)

    expect(values).not.toHaveProperty('smtpPassword')
    expect(Object.values(values)).not.toContain(null)
  })

  it('sends the password when one was typed', () => {
    const settings = emailSettings()
    const initial = emailFormValues(settings)

    expect(buildEmailUpdateValues(settings, initial, { ...initial, smtpPassword: 's3cret' })).toEqual({ smtpPassword: 's3cret' })
  })

  it('sends an empty password when Clear was pressed, whatever the field holds', () => {
    const settings = emailSettings({ smtpPassword: 'override' })
    const initial = emailFormValues(settings)

    expect(buildEmailUpdateValues(settings, initial, { ...initial, smtpPassword: 'ignored', smtpPasswordCleared: true })).toEqual({ smtpPassword: '' })
  })

  it('sends own overrides and changed properties, and leaves untouched defaults out', () => {
    const settings = emailSettings({ smtpServer: 'override', senderName: 'default' })
    const initial = emailFormValues(settings)

    expect(buildEmailUpdateValues(settings, initial, { ...initial, senderName: 'Changed' })).toEqual({ smtpServer: 'smtp.example.com', senderName: 'Changed' })
  })

  it('sends the port as a number, read whichever shape the input handed over', () => {
    const settings = emailSettings()
    const initial = emailFormValues(settings)

    expect(buildEmailUpdateValues(settings, initial, { ...initial, smtpPort: ' 2525 ' })).toEqual({ smtpPort: 2525 })
    expect(buildEmailUpdateValues(settings, initial, { ...initial, smtpPort: 2525 })).toEqual({ smtpPort: 2525 })
    expect(buildEmailUpdateValues(settings, initial, { ...initial, smtpPort: 587 })).toEqual({})
  })

  it('starts the password field empty and uncleared whatever is stored', () => {
    const values = emailFormValues(emailSettings({ smtpPassword: 'override' }, true))

    expect(values.smtpPassword).toBe('')
    expect(values.smtpPasswordCleared).toBe(false)
    expect(values.smtpPort).toBe('587')
  })
})

describe('isValidTitleTemplate', () => {
  it('needs the %s placeholder', () => {
    expect(isValidTitleTemplate('%s | Example')).toBe(true)
    expect(isValidTitleTemplate('Example')).toBe(false)
    expect(isValidTitleTemplate('')).toBe(false)
  })
})

describe('isValidSiteUrl', () => {
  it.each(['', 'https://www.example.com', 'http://localhost:3000', 'https://example.com/'])('accepts %j', (value) => {
    expect(isValidSiteUrl(value)).toBe(true)
  })

  it.each(['example.com', 'ftp://example.com', 'https://example.com/blog', 'https://example.com?x=1'])('refuses %j', (value) => {
    expect(isValidSiteUrl(value)).toBe(false)
  })
})

describe('buildSeoUpdateValues', () => {
  it('sends what changed and what is already set here, and nothing else', () => {
    const settings = seoSettings({ siteName: 'override' })
    const initial = seoFormValues(settings)

    expect(buildSeoUpdateValues(settings, initial, { ...initial, allowIndexing: false })).toEqual({ siteName: 'Example', allowIndexing: false })
  })

  it('drops a trailing slash from the site address', () => {
    const settings = seoSettings()
    const initial = seoFormValues(settings)

    expect(buildSeoUpdateValues(settings, initial, { ...initial, siteUrl: ' https://shop.example.com/ ' })).toEqual({ siteUrl: 'https://shop.example.com' })
  })

  it('sends nothing for an untouched form of defaults', () => {
    const settings = seoSettings()
    const initial = seoFormValues(settings)

    expect(buildSeoUpdateValues(settings, initial, initial)).toEqual({})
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
  it('sends nothing when the list is the default and untouched', () => {
    const settings = filesSettings(['pdf'], 'default')
    const values = filesFormValues(settings)

    expect(buildFilesUpdateValues(settings, values, values)).toEqual({})
  })

  it('keeps an own list even when untouched, so saving does not drop it', () => {
    const settings = filesSettings(['pdf'], 'override')
    const values = filesFormValues(settings)

    expect(buildFilesUpdateValues(settings, values, values)).toEqual({ allowedExtensions: ['pdf'] })
  })

  it('sends the whole edited list, an empty one included', () => {
    const settings = filesSettings(['pdf', 'png'])
    const initial = filesFormValues(settings)

    expect(buildFilesUpdateValues(settings, initial, { allowedExtensions: ['png', 'zip'], pendingExtensions: '' })).toEqual({ allowedExtensions: ['png', 'zip'] })
    expect(buildFilesUpdateValues(settings, initial, { allowedExtensions: [], pendingExtensions: '' })).toEqual({ allowedExtensions: [] })
  })

  it('never sends the add box text', () => {
    const settings = filesSettings(['pdf'])

    expect(buildFilesUpdateValues(settings, filesFormValues(settings), { allowedExtensions: ['pdf', 'png'], pendingExtensions: 'zip' })).toEqual({ allowedExtensions: ['pdf', 'png'] })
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
    expect(hasOwnOverride(auditLogSources(auditLogSettings(90, 'override')))).toBe(true)
    expect(hasOwnOverride(auditLogSources(auditLogSettings()))).toBe(false)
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

    expect(buildAuditLogUpdateValues(settings, values, values)).toEqual({})
  })

  it('sends a changed period as a number', () => {
    const settings = auditLogSettings()

    expect(buildAuditLogUpdateValues(settings, auditLogFormValues(settings), { retentionDays: 90 })).toEqual({ retentionDays: 90 })
  })

  it('keeps an untouched period that is already set here', () => {
    const settings = auditLogSettings(90, 'override')
    const values = auditLogFormValues(settings)

    expect(buildAuditLogUpdateValues(settings, values, values)).toEqual({ retentionDays: 90 })
  })

  it('never sends an emptied period', () => {
    const settings = auditLogSettings(90, 'override')

    expect(buildAuditLogUpdateValues(settings, auditLogFormValues(settings), { retentionDays: '' })).toEqual({})
  })
})
