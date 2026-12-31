import { beforeEach, describe, expect, it, vi } from 'vitest'
import { runRowAction } from './row-action'

const { apiErrorAlert, errorAlert, toast } = vi.hoisted(() => ({ apiErrorAlert: vi.fn(), errorAlert: vi.fn(async () => undefined), toast: vi.fn() }))

vi.mock('./api-error-alert', () => ({ apiErrorAlert }))
vi.mock('./notification', () => ({ errorAlert, successToast: { fire: toast } }))

const confirm = (isConfirmed: boolean) => async () => ({ isConfirmed })

beforeEach(() => {
  vi.clearAllMocks()
})

describe('runRowAction', () => {
  it('does nothing when the user does not confirm', async () => {
    const run = vi.fn(async () => ({ data: {} }))

    expect(await runRowAction({ confirm: confirm(false), run, successText: 'Deleted' })).toBe(false)
    expect(run).not.toHaveBeenCalled()
    expect(toast).not.toHaveBeenCalled()
  })

  it.each([{ success: true }, { id: 'row-1' }, undefined])('says it is done when the answer is %j', async (data) => {
    expect(await runRowAction({ confirm: confirm(true), run: async () => ({ data }), successText: 'Deleted' })).toBe(true)
    expect(toast).toHaveBeenCalledExactlyOnceWith({ text: 'Deleted' })
  })

  it('runs at once when there is nothing to confirm', async () => {
    expect(await runRowAction({ run: async () => ({ data: {} }), successText: 'Read' })).toBe(true)
    expect(toast).toHaveBeenCalledExactlyOnceWith({ text: 'Read' })
  })

  it('shows why the request failed, and no success', async () => {
    const error = { status: 500, data: undefined }

    expect(await runRowAction({ run: async () => ({ error }), successText: 'Deleted' })).toBe(false)
    expect(apiErrorAlert).toHaveBeenCalledExactlyOnceWith(error)
    expect(toast).not.toHaveBeenCalled()
  })

  it('shows the message of an answer that says it did not succeed', async () => {
    expect(await runRowAction({ run: async () => ({ data: { success: false, message: 'Still in use' } }), successText: 'Deleted' })).toBe(false)
    expect(errorAlert).toHaveBeenCalledExactlyOnceWith({ text: 'Still in use' })
    expect(toast).not.toHaveBeenCalled()
  })

  it('claims no success for an answer that failed without a message', async () => {
    expect(await runRowAction({ run: async () => ({ data: { success: false } }), successText: 'Deleted' })).toBe(false)
    expect(errorAlert).not.toHaveBeenCalled()
    expect(toast).not.toHaveBeenCalled()
  })
})
