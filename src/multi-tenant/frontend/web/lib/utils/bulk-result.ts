import { getTranslation, humanizeKey } from '@/i18n'
import type { BulkSkippedDto } from '@/store/api'
import { errorMessageList } from './api-error-alert'
import { successToast, warningAlert } from './notification'

/** How many rows a bulk action skipped for one reason. */
export interface SkippedGroup {
  code: string
  count: number
}

/** Groups skipped rows by their code, the most frequent reason first; reasons of equal count keep the order they came in. */
export function groupSkipped(skipped: Pick<BulkSkippedDto<unknown>, 'code'>[]): SkippedGroup[] {
  const counts = new Map<string, number>()
  for (const { code } of skipped) counts.set(code, (counts.get(code) ?? 0) + 1)
  return [...counts].map(([code, count]) => ({ code, count })).sort((a, b) => b.count - a.count)
}

/** What {@link showBulkResult} reports: a bulk endpoint's answer and the translated line saying how many rows changed. */
export interface BulkResult {
  succeeded: number
  skipped: BulkSkippedDto<string>[]
  successText: string
  /** Runs once the warning is closed and SweetAlert2 has returned focus, which may have gone to a control the action removed. */
  onClose?: () => void
}

/**
 * Reports a bulk action's answer: a toast when every row changed, otherwise a warning listing why rows were
 * skipped, grouped by reason. The body is built from DOM nodes with `textContent`, since a reason is a
 * translation and may carry markup. Clear the table's selection before calling it, so that closing the
 * dialog returns focus to a control that still exists.
 */
export async function showBulkResult({ succeeded, skipped, successText, onClose }: BulkResult): Promise<void> {
  if (skipped.length === 0) {
    await successToast.fire({ text: successText })
    return
  }

  const { t } = getTranslation()
  const reasons = groupSkipped(skipped).map(({ code, count }) => {
    const reason = t(`error.server.${code}`) || humanizeKey(code)
    return t('table.bulk.reason', { reason, count }) || `${reason} (${count})`
  })

  const body = document.createElement('div')
  const summary = document.createElement('p')
  summary.textContent = t('table.bulk.skipped', { count: skipped.length }) || `Skipped: ${skipped.length}`
  summary.style.marginBottom = '0.5rem'
  body.appendChild(summary)
  const list = errorMessageList(reasons)
  if (list) body.appendChild(list)

  await warningAlert({ titleText: succeeded > 0 ? successText : t('table.bulk.nothingChanged') || 'Nothing was changed', html: body, ...(onClose && { didClose: onClose }) })
}
