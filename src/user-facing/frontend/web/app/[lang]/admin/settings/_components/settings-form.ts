import type { AuditLogSettingsDto, EmailSettingsDto, FilesSettingsDto, SettingSource, GeneralSettingsDto, SeoSettingsDto } from '@/store/api/settings'

/** How a property's value reads to the administrator on this screen: set here, or the default. */
export type SourceMarker = 'own' | 'default'

/**
 * Whether a source is the site's own override. Anything but the default layer counts, so the screen
 * keeps working whatever the API calls the layer it writes to.
 */
const isOwn = (source: SettingSource): boolean => source !== 'default'

/** The marker a property's source earns. */
export const markerOf = (source: SettingSource): SourceMarker => (isOwn(source) ? 'own' : 'default')

/** Whether any of the given sources is the site's own - what decides "Customized" and the Reset button. */
export const hasOwnOverride = (sources: SettingSource[]): boolean => sources.some(isOwn)

/** The sources of every property of the `General` setting. */
export const generalSources = (settings: GeneralSettingsDto): SettingSource[] => [settings.isEmailVerificationRequired.source, settings.isSignupEnabled.source]

/** The sources of every property of the `Email` setting, the password included. */
export const emailSources = (settings: EmailSettingsDto): SettingSource[] => [
  settings.smtpServer.source,
  settings.smtpPort.source,
  settings.smtpUsername.source,
  settings.smtpPassword.source,
  settings.senderEmail.source,
  settings.senderName.source,
]

/** The General card's form values. */
export interface GeneralFormValues {
  isEmailVerificationRequired: boolean
  isSignupEnabled: boolean
}

/**
 * The Email card's form values. The port starts as text, but a number input hands Formik a number once
 * typed (or `''` when emptied), so it is read through `portText`. The password always starts empty.
 */
export interface EmailFormValues {
  smtpServer: string
  smtpPort: string | number
  smtpUsername: string
  /** What the administrator typed - empty means "not touched". */
  smtpPassword: string
  /** Set by the Clear button: the scope's own password is removed on save. */
  smtpPasswordCleared: boolean
  senderEmail: string
  senderName: string
}

/** The General form seeded from the resolved setting. */
export const generalFormValues = (settings: GeneralSettingsDto): GeneralFormValues => ({
  isEmailVerificationRequired: settings.isEmailVerificationRequired.value,
  isSignupEnabled: settings.isSignupEnabled.value,
})

/** The Email form seeded from the resolved setting. */
export const emailFormValues = (settings: EmailSettingsDto): EmailFormValues => ({
  smtpServer: settings.smtpServer.value,
  smtpPort: String(settings.smtpPort.value),
  smtpUsername: settings.smtpUsername.value,
  smtpPassword: '',
  smtpPasswordCleared: false,
  senderEmail: settings.senderEmail.value,
  senderName: settings.senderName.value,
})

/** The port as trimmed text, whichever shape the input handed over. */
export const portText = (value: string | number | null | undefined): string => (value === null || value === undefined ? '' : String(value).trim())

/** Whether the port is a whole number the API will accept. */
export const isValidPort = (value: string | number | null | undefined): boolean => {
  const trimmed = portText(value)
  if (!/^\d+$/.test(trimmed)) return false
  const port = Number(trimmed)
  return port >= 1 && port <= 65535
}

/** The `PUT /settings/General` values: what the site overrides. */
export type GeneralUpdateValues = { isEmailVerificationRequired?: boolean; isSignupEnabled?: boolean }

/** The `PUT /settings/Email` values: what the site overrides, the password by its own rules. */
export type EmailUpdateValues = {
  smtpServer?: string
  smtpPort?: number
  smtpUsername?: string
  smtpPassword?: string
  senderEmail?: string
  senderName?: string
}

/**
 * Whether a property belongs in the replace-semantics body: the site already overrides it (leaving it
 * out would stop overriding it), or the administrator changed it here.
 */
const inOverrideSet = (source: SettingSource, changed: boolean): boolean => isOwn(source) || changed

/** The `PUT` body for the General card. */
export const buildGeneralUpdateValues = (settings: GeneralSettingsDto, initial: GeneralFormValues, current: GeneralFormValues): GeneralUpdateValues => {
  const values: GeneralUpdateValues = {}
  if (inOverrideSet(settings.isEmailVerificationRequired.source, current.isEmailVerificationRequired !== initial.isEmailVerificationRequired)) {
    values.isEmailVerificationRequired = current.isEmailVerificationRequired
  }
  if (inOverrideSet(settings.isSignupEnabled.source, current.isSignupEnabled !== initial.isSignupEnabled)) {
    values.isSignupEnabled = current.isSignupEnabled
  }
  return values
}

/**
 * The `PUT` body for the Email card. Every non-secret property the scope overrides or the
 * administrator changed is sent, the port as a number. The password follows the API's secret rules
 * instead: sent when something was typed, sent as `""` when Clear was pressed, and otherwise left out
 * altogether - which keeps whatever the site has stored - so an untouched field never sends an empty
 * or null value.
 */
export const buildEmailUpdateValues = (
  settings: EmailSettingsDto,
  initial: EmailFormValues,
  current: EmailFormValues,
): EmailUpdateValues => {
  const values: EmailUpdateValues = {}

  if (inOverrideSet(settings.smtpServer.source, current.smtpServer !== initial.smtpServer)) values.smtpServer = current.smtpServer
  if (inOverrideSet(settings.smtpPort.source, portText(current.smtpPort) !== portText(initial.smtpPort))) values.smtpPort = Number(portText(current.smtpPort))
  if (inOverrideSet(settings.smtpUsername.source, current.smtpUsername !== initial.smtpUsername)) values.smtpUsername = current.smtpUsername
  if (inOverrideSet(settings.senderEmail.source, current.senderEmail !== initial.senderEmail)) values.senderEmail = current.senderEmail
  if (inOverrideSet(settings.senderName.source, current.senderName !== initial.senderName)) values.senderName = current.senderName

  if (current.smtpPasswordCleared) values.smtpPassword = ''
  else if (current.smtpPassword.length > 0) values.smtpPassword = current.smtpPassword

  return values
}

/** The sources of every property of the `Seo` setting. */
export const seoSources = (settings: SeoSettingsDto): SettingSource[] => Object.values(settings).map((property) => property.source)

/** The SEO card's form values. */
export interface SeoFormValues {
  siteName: string
  titleTemplate: string
  defaultDescription: string
  /** A stored file's id, or `''` for none. */
  defaultOgImageFileId: string
  twitterSite: string
  siteUrl: string
  allowIndexing: boolean
  robotsExtra: string
}

/** The SEO form seeded from the resolved setting. */
export const seoFormValues = (settings: SeoSettingsDto): SeoFormValues => ({
  siteName: settings.siteName.value,
  titleTemplate: settings.titleTemplate.value,
  defaultDescription: settings.defaultDescription.value,
  defaultOgImageFileId: settings.defaultOgImageFileId.value,
  twitterSite: settings.twitterSite.value,
  siteUrl: settings.siteUrl.value,
  allowIndexing: settings.allowIndexing.value,
  robotsExtra: settings.robotsExtra.value,
})

/** The `PUT /settings/Seo` values: what the site overrides. */
export type SeoUpdateValues = Partial<SeoFormValues>

/** Whether a title template is usable: it must carry `%s`, where each page's own title goes. */
export const isValidTitleTemplate = (value: string | null | undefined): boolean => !!value && value.includes('%s')

/** Whether a site address is an absolute http(s) origin with no path or query (a trailing slash is dropped on save) - empty counts as "not set". */
export const isValidSiteUrl = (value: string | null | undefined): boolean => {
  const trimmed = (value ?? '').trim()
  if (!trimmed) return true
  try {
    const url = new URL(trimmed)
    return (url.protocol === 'http:' || url.protocol === 'https:') && url.origin === trimmed.replace(/\/+$/, '')
  } catch {
    return false
  }
}

/** The `PUT` body for the SEO card: every property the site overrides or the administrator changed, the site address without a trailing slash. */
export const buildSeoUpdateValues = (settings: SeoSettingsDto, initial: SeoFormValues, current: SeoFormValues): SeoUpdateValues => {
  const values: Record<string, string | boolean> = {}
  for (const field of Object.keys(initial) as (keyof SeoFormValues)[]) {
    const value = field === 'siteUrl' ? current.siteUrl.trim().replace(/\/+$/, '') : current[field]
    if (inOverrideSet(settings[field].source, value !== initial[field])) values[field] = value
  }
  return values as SeoUpdateValues
}

/**
 * Extensions no setting can allow - an exact copy of the API's `FileTypePolicy.DeniedExtensions`: a
 * browser renders or runs them as a page, a script or a stylesheet, or the operating system runs them
 * as a program. The API refuses a list naming one (`fileExtensionDenied`); the card refuses it first.
 */
export const DENIED_EXTENSIONS: ReadonlySet<string> = new Set([
  'html', 'htm', 'xhtml', 'shtml', 'svg', 'svgz', 'xml', 'xsl', 'js', 'mjs', 'css', 'swf',
  'xht', 'xhtm', 'shtm', 'mht', 'mhtml', 'xslt', 'cjs',
  'exe', 'dll', 'bat', 'cmd', 'ps1', 'sh', 'msi', 'jar', 'php', 'phtml', 'asp', 'aspx',
  'com', 'scr', 'pif', 'hta', 'vbs', 'vbe', 'jse', 'wsf', 'wsh', 'lnk', 'reg', 'cpl', 'msp',
])

/** The shape the API accepts for an allowed extension (`FileTypePolicy.IsWellFormed`): 1 to 16 lowercase letters or digits. */
const EXTENSION_PATTERN = /^[a-z0-9]{1,16}$/

/**
 * One typed entry in the form the API stores: trimmed, lowercase, with its leading dots removed
 * (`.PNG` becomes `png`). The API does not normalise, so every entry is sent through this first.
 */
export const normalizeExtension = (entry: string): string => entry.trim().toLowerCase().replace(/^\.+/, '')

/** Why an entry cannot be allowed: not a plain extension, or on the deny list. */
export type ExtensionProblem = 'invalid' | 'denied'

/** What is wrong with a normalised extension, or `null` when the API will accept it. */
export const extensionProblemOf = (extension: string): ExtensionProblem | null => {
  if (!EXTENSION_PATTERN.test(extension)) return 'invalid'
  if (DENIED_EXTENSIONS.has(extension)) return 'denied'
  return null
}

/** One entry the add row refused: the text as typed, what it normalised to, and why. */
export interface RejectedExtension {
  entry: string
  extension: string
  problem: ExtensionProblem
}

/** What adding typed text to the list produced. */
export interface AddExtensionsResult {
  /** The list with every acceptable new entry appended, in the order typed. */
  extensions: string[]
  /** The entries refused, in the order typed. */
  rejected: RejectedExtension[]
  /** What stays in the input: the refused entries as typed, so they can be corrected. */
  remainder: string
}

/**
 * Adds what was typed or pasted into the add row: split on commas, semicolons and whitespace, each
 * piece normalised and checked. Acceptable entries are appended; one already listed (or repeated in
 * the same text) is skipped silently; a refused one is reported and kept in the remainder, while the
 * valid entries beside it are still added.
 */
export const addExtensions = (current: readonly string[], text: string): AddExtensionsResult => {
  const extensions = [...current]
  const rejected: RejectedExtension[] = []
  for (const entry of text.split(/[\s,;]+/)) {
    if (entry.length === 0) continue
    const extension = normalizeExtension(entry)
    if (extension.length === 0) continue
    const problem = extensionProblemOf(extension)
    if (problem) rejected.push({ entry, extension, problem })
    else if (!extensions.includes(extension)) extensions.push(extension)
  }
  return { extensions, rejected, remainder: rejected.map((item) => item.entry).join(', ') }
}

/** The first entry of a list the API would refuse, with why - what the submit-time check reports. */
export const firstRejectedExtension = (extensions: readonly string[]): RejectedExtension | null => {
  for (const extension of extensions) {
    const problem = extensionProblemOf(extension)
    if (problem) return { entry: extension, extension, problem }
  }
  return null
}

/** The sources of every property of the `Files` setting. */
export const filesSources = (settings: FilesSettingsDto): SettingSource[] => [settings.allowedExtensions.source]

/** The Files card's form values: the allowed list, in the order it is shown, and the add box's text. */
export interface FilesFormValues {
  allowedExtensions: string[]
  /** What is typed in the add box and not yet added - Save adds it first. Never sent as it is. */
  pendingExtensions: string
}

/** The Files form seeded from the resolved setting, with an empty add box. */
export const filesFormValues = (settings: FilesSettingsDto): FilesFormValues => ({ allowedExtensions: [...settings.allowedExtensions.value], pendingExtensions: '' })

/** What Save makes of the add box: the list with its entries merged in, and whether it may be sent. */
export interface PendingMergeResult {
  /** `false` when an entry was refused - nothing is sent, and the refusals are shown. */
  ok: boolean
  /** The list with every acceptable entry of the box added, exactly as the Add button would. */
  allowedExtensions: string[]
  rejected: RejectedExtension[]
  /** What stays in the box: the refused entries as typed. */
  remainder: string
}

/**
 * What Save does with the add box before sending: its entries are merged into the list as the Add
 * button would merge them, and the save goes ahead only when none was refused.
 */
export const mergePendingExtensions = (values: FilesFormValues): PendingMergeResult => {
  const result = addExtensions(values.allowedExtensions, values.pendingExtensions)
  return { ok: result.rejected.length === 0, allowedExtensions: result.extensions, rejected: result.rejected, remainder: result.remainder }
}

/** Whether two lists hold the same extensions in the same order. */
export const sameExtensions = (a: readonly string[], b: readonly string[]): boolean => a.length === b.length && a.every((extension, index) => extension === b[index])

/** The `PUT /settings/Files` values: the list the site overrides, replaced whole. */
export type FilesUpdateValues = { allowedExtensions?: string[] }

/**
 * The `PUT` body for the Files card. The list is one property, so it is sent whole when the site
 * already overrides it or the administrator changed it - an empty list included, which refuses every
 * upload. The add box's text never reaches it - `mergePendingExtensions` folds it into the list first.
 */
export const buildFilesUpdateValues = (settings: FilesSettingsDto, initial: FilesFormValues, current: FilesFormValues): FilesUpdateValues =>
  inOverrideSet(settings.allowedExtensions.source, !sameExtensions(current.allowedExtensions, initial.allowedExtensions))
    ? { allowedExtensions: [...current.allowedExtensions] }
    : {}

/** The shortest and longest period the API accepts for the audit log, in days (`AuditLogSettings` on the API). */
export const MIN_RETENTION_DAYS = 30
export const MAX_RETENTION_DAYS = 3650

/** The sources of every property of the `AuditLog` setting. */
export const auditLogSources = (settings: AuditLogSettingsDto): SettingSource[] => [settings.retentionDays.source]

/**
 * The Audit log card's form values. The period is a number from the start, as the number input hands
 * Formik one once typed (or `''` when emptied), so retyping the original leaves the form unedited.
 */
export interface AuditLogFormValues {
  retentionDays: number | ''
}

/** The Audit log form seeded from the resolved setting. */
export const auditLogFormValues = (settings: AuditLogSettingsDto): AuditLogFormValues => ({ retentionDays: settings.retentionDays.value })

/** Whether the period is a whole number of days the API will accept. */
export const isValidRetentionDays = (value: number | '' | null | undefined): value is number =>
  typeof value === 'number' && Number.isInteger(value) && value >= MIN_RETENTION_DAYS && value <= MAX_RETENTION_DAYS

/** The `PUT /settings/AuditLog` values: what the site overrides. */
export type AuditLogUpdateValues = { retentionDays?: number }

/** The `PUT` body for the Audit log card. An emptied period is never sent - the card's validation refuses it first. */
export const buildAuditLogUpdateValues = (settings: AuditLogSettingsDto, initial: AuditLogFormValues, current: AuditLogFormValues): AuditLogUpdateValues =>
  current.retentionDays !== '' && inOverrideSet(settings.retentionDays.source, current.retentionDays !== initial.retentionDays) ? { retentionDays: current.retentionDays } : {}
