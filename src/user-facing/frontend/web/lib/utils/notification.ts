import { getTranslation } from '@/i18n'
import { SweetAlertOptions, SweetAlertResult } from 'sweetalert2'

const Swal = (await import('sweetalert2')).default

/**
 * The SweetAlert2 options that render a string as HTML. The helpers here accept none of them: a
 * translated string can carry markup (a tenant administrator can override any translation) and so
 * can a server message, so every dialog shows plain text through `titleText` and `text`, and content
 * that needs structure is a DOM node built with `textContent`, passed as `html`.
 */
type HtmlStringOption =
  | 'title'
  | 'html'
  | 'footer'
  | 'iconHtml'
  | 'loaderHtml'
  | 'closeButtonHtml'
  | 'progressSteps'
  | 'inputLabel'
  | 'inputPlaceholder'
  | 'inputOptions'
  | 'validationMessage'

/** Dialog and toast options with every text field plain text: `titleText`/`text`, and `html` only as a DOM node. */
export type TextAlertOptions = Omit<SweetAlertOptions, HtmlStringOption> & {
  /** Structured body content, built from DOM nodes whose text is set with `textContent` — never an HTML string. */
  html?: HTMLElement
}

/** The string options SweetAlert2 parses as HTML that a plain-text caller may still reach; each is escaped. */
const escapedStringOptions = [
  'confirmButtonText',
  'cancelButtonText',
  'denyButtonText',
  'footer',
  'iconHtml',
  'loaderHtml',
  'closeButtonHtml',
  'inputLabel',
  'inputPlaceholder',
  'validationMessage',
] as const

/** Escapes the HTML-significant characters, so a string SweetAlert2 parses as HTML renders as its own text. */
export function escapeHtml(value: string): string {
  return value.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;').replace(/'/g, '&#39;')
}

/**
 * Turns plain-text options into what SweetAlert2 is given. Button labels are escaped; a string `title`
 * or `html` that got past the type (through a cast) is moved to `titleText`/`text` rather than parsed;
 * the other string options SweetAlert2 parses as HTML are escaped, and anything else that would be parsed
 * (a non-string title or footer, a non-element html, progress steps, input options) is dropped.
 */
export function toSweetAlertOptions(options: TextAlertOptions): SweetAlertOptions {
  const safe: Record<string, unknown> = { ...options }
  if (typeof safe.title === 'string') {
    // The caller's own title wins over a helper's default titleText.
    if (safe.title) safe.titleText = safe.title
    delete safe.title
  }
  if (typeof safe.html === 'string') {
    if (!safe.text) safe.text = safe.html
    delete safe.html
  }
  // Anything else in these slots would be stringified and parsed as markup: drop it.
  if ('title' in safe) delete safe.title
  if ('html' in safe && (safe.html as { nodeType?: number } | null)?.nodeType !== 1) delete safe.html
  if ('footer' in safe && typeof safe.footer !== 'string') delete safe.footer
  // Each step and option label is parsed as markup; no plain-text caller needs them.
  delete safe.progressSteps
  delete safe.inputOptions
  for (const key of escapedStringOptions) {
    const value = safe[key]
    if (typeof value === 'string') safe[key] = escapeHtml(value)
  }
  return safe as SweetAlertOptions
}

/** A toast whose `fire` takes plain-text options only. */
export interface TextToast {
  fire(options: TextAlertOptions): Promise<SweetAlertResult<unknown>>
}

/** Wraps a SweetAlert2 mixin so everything it shows goes through {@link toSweetAlertOptions}. */
function textToast(mixin: typeof Swal): TextToast {
  return { fire: (options) => mixin.fire(toSweetAlertOptions(options)) }
}

/**
 * Centres the toast over the page header and places it 2px below the header's bottom edge,
 * measured at open time so it follows the sidebar width, the menu layout and a scrolled-away header.
 */
function placeToastBelowHeader(): void {
  const container = Swal.getContainer()
  const header = document.querySelector('header')
  if (!container || !header) return
  const rect = header.getBoundingClientRect()
  container.style.top = `${Math.max(rect.bottom, 0)}px`
  container.style.paddingTop = '2px'
  container.style.left = `${rect.left + rect.width / 2}px`
}

/** Generic, top-center toast with a 3s timer. */
export const toast = textToast(
  Swal.mixin({
    toast: true,
    position: 'top',
    willOpen: placeToastBelowHeader,
    timer: 3000,
    timerProgressBar: true,
    showConfirmButton: false,
    showCloseButton: true,
  }),
)
/** Success toast (top-center, success icon, 5s timer). */
export const successToast = textToast(
  Swal.mixin({
    toast: true,
    position: 'top',
    willOpen: placeToastBelowHeader,
    timer: 5000,
    icon: 'success',
    timerProgressBar: true,
    showConfirmButton: false,
    showCloseButton: true,
  }),
)
/** Error toast (top-center, error icon, 7s timer). */
export const errorToast = textToast(
  Swal.mixin({
    toast: true,
    position: 'top',
    willOpen: placeToastBelowHeader,
    timer: 7000,
    icon: 'error',
    timerProgressBar: true,
    showConfirmButton: false,
    showCloseButton: true,
  }),
)

/**
 * Wraps SweetAlert2.fire, applying localized default button labels
 * (common.ok, common.cancel) and the design system's button classes, so the
 * dialog follows the light/dark theme. Every text it shows is plain text
 * ({@link TextAlertOptions}). Returns the SweetAlert2 result promise.
 */
export async function sweetAlert(params: TextAlertOptions, tone: 'primary' | 'danger' = 'primary'): Promise<SweetAlertResult<unknown>> {
  const { t } = getTranslation()
  const customClass = typeof params.customClass === 'object' ? params.customClass : {}
  const result = await Swal.fire(
    toSweetAlertOptions({
      ...params,
      confirmButtonText: params.confirmButtonText ? params.confirmButtonText : t('common.ok') || 'OK',
      cancelButtonText: params.cancelButtonText ? params.cancelButtonText : t('common.cancel') || 'Cancel',
      buttonsStyling: false,
      reverseButtons: params.reverseButtons ?? true,
      customClass: {
        confirmButton: tone === 'danger' ? 'btn btn-danger' : 'btn btn-primary',
        cancelButton: 'btn btn-secondary',
        denyButton: 'btn btn-secondary',
        ...customClass,
      },
    }),
  )
  return result
}

/** Pre-configured sweetAlert call with success title/icon defaults. */
export async function successAlert(params: TextAlertOptions): Promise<SweetAlertResult<unknown>> {
  const { t } = getTranslation()
  return sweetAlert({ ...params, titleText: params.titleText || t('common.success') || 'Success', icon: params.icon || 'success' })
}

/** Pre-configured sweetAlert call with error title/icon defaults. */
export async function errorAlert(params: TextAlertOptions): Promise<SweetAlertResult<unknown>> {
  const { t } = getTranslation()
  return sweetAlert({ ...params, titleText: params.titleText || t('common.error') || 'Error', icon: params.icon || 'error' })
}

/** Pre-configured sweetAlert call with warning title/icon defaults. */
export async function warningAlert(params: TextAlertOptions): Promise<SweetAlertResult<unknown>> {
  const { t } = getTranslation()
  return sweetAlert({ ...params, titleText: params.titleText || t('common.warning') || 'Warning', icon: params.icon || 'warning' })
}

/** Pre-configured sweetAlert call with info title/icon defaults. */
export async function infoAlert(params: TextAlertOptions): Promise<SweetAlertResult<unknown>> {
  const { t } = getTranslation()
  return sweetAlert({ ...params, titleText: params.titleText || t('common.info') || 'Info', icon: params.icon || 'info' })
}

/** Pre-configured sweetAlert call for confirmation dialogs (question icon, default confirm/cancel labels and cancel button). */
export async function confirmAlert(params: TextAlertOptions): Promise<SweetAlertResult<unknown>> {
  const { t } = getTranslation()
  return sweetAlert({
    ...params,
    icon: params.icon || 'question',
    showCancelButton: params.showCancelButton ?? true,
    confirmButtonText: params.confirmButtonText || t('common.confirm') || 'Confirm',
    cancelButtonText: params.cancelButtonText || t('common.cancel') || 'Cancel',
  })
}

/** Pre-configured sweetAlert call for destructive confirmations (warning icon, red confirm button, localized delete/cancel labels). */
export async function confirmDeleteAlert(params: TextAlertOptions): Promise<SweetAlertResult<unknown>> {
  const { t } = getTranslation()
  return sweetAlert(
    {
      ...params,
      icon: params.icon || 'warning',
      showCancelButton: params.showCancelButton ?? true,
      confirmButtonText: params.confirmButtonText || t('common.deleteConfirm') || 'Yes, delete it',
      cancelButtonText: params.cancelButtonText || t('common.cancel') || 'Cancel',
    },
    'danger',
  )
}
