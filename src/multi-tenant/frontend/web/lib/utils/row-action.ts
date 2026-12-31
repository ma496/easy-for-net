import { apiErrorAlert } from './api-error-alert'
import type { ApiError } from './api-error-helpers'
import { errorAlert, successToast } from './notification'

/** What {@link runRowAction} does to one row. */
export interface RowAction {
  /** Asks first, with `confirmDeleteAlert` or `confirmAlert`. Left out, the action runs at once. */
  confirm?: () => Promise<{ isConfirmed: boolean }>
  /** Sends the request. */
  run: () => PromiseLike<{ data?: unknown; error?: ApiError }>
  /** The toast shown once it is done, translated. */
  successText: string
}

/** The answer of an endpoint that can refuse without an error status. */
const isRefusal = (data: unknown): data is { success: false; message?: string } => typeof data === 'object' && data !== null && 'success' in data && !data.success

/**
 * Runs an action on a single row: asks the user, sends the request, then shows why it failed or that it is done.
 * Answers whether it was done. A bulk action reports with `showBulkResult` instead.
 */
export async function runRowAction({ confirm, run, successText }: RowAction): Promise<boolean> {
  if (confirm && !(await confirm()).isConfirmed) return false

  const { data, error } = await run()
  if (error) {
    apiErrorAlert(error)
    return false
  }
  if (isRefusal(data)) {
    if (data.message) await errorAlert({ text: data.message })
    return false
  }

  void successToast.fire({ text: successText })
  return true
}
