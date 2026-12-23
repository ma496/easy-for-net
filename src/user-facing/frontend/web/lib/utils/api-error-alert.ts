import { getTranslation } from '@/i18n'
import { errorAlert } from './notification'
import { ApiError, getApiErrorMessages } from './api-error-helpers'

/**
 * The messages as a centred list built from DOM nodes, each message set with `textContent`, so a
 * server message or a translation carrying markup shows as the text it is and is never parsed.
 */
export function errorMessageList(messages: string[]): HTMLElement | undefined {
  if (messages.length === 0) return undefined
  const list = document.createElement('ul')
  list.style.textAlign = 'center'
  list.style.margin = '0'
  list.style.paddingInlineStart = '1.2rem'
  for (const message of messages) {
    const item = document.createElement('li')
    item.textContent = message
    list.appendChild(item)
  }
  return list
}

/**
 * Shows a failed request's messages in an error dialog. `onClose` runs once the dialog is gone and SweetAlert2
 * has returned focus, so it may move focus itself; it runs at once when there is nothing to show.
 */
export function apiErrorAlert(error: ApiError, ignoreStatuses?: number[], onClose?: () => void) {
  const { t } = getTranslation()
  const parsed = getApiErrorMessages(error, t, ignoreStatuses ?? [])
  if (!parsed) {
    onClose?.()
    return
  }

  errorAlert({ titleText: parsed.title, html: errorMessageList(parsed.messages), ...(onClose && { didClose: onClose }) })
}
