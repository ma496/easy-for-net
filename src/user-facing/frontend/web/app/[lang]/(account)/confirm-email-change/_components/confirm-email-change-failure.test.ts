import { describe, expect, it } from 'vitest'
import { confirmEmailChangeFailure } from './confirm-email-change-failure'

/** A 400 shaped as the API answers it: the code under `generalErrors`, its message already translated. */
const refusal = (code: string) => ({
  status: 400,
  data: { errors: [{ name: 'generalErrors', code, reason: 'translated by the API' }] },
})

describe('confirmEmailChangeFailure', () => {
  it('names the taken address when another account took it since the change was requested', () => {
    expect(confirmEmailChangeFailure(refusal('emailAlreadyExists'))).toBe('emailTaken')
  })

  it.each(['invalidToken', 'tokenExpired'])('reads %s as a link that is no good', (code) => {
    expect(confirmEmailChangeFailure(refusal(code))).toBe('invalidLink')
  })

  it('reads a failure with no code - a server error, a dropped connection, no token at all - as a link that is no good', () => {
    expect(confirmEmailChangeFailure({ status: 500, data: {} })).toBe('invalidLink')
    expect(confirmEmailChangeFailure({ status: 'FETCH_ERROR', error: 'TypeError: Failed to fetch' })).toBe('invalidLink')
    expect(confirmEmailChangeFailure(undefined)).toBe('invalidLink')
  })
})
