import { describe, expect, it } from 'vitest'
import { shouldClearRetryOnUsernameChange, type SigninRetry } from './signin-retry'

const refusal = (code: SigninRetry['code'], username?: string): SigninRetry => ({ code, message: 'Refused.', until: Date.now() + 60_000, username })

describe('shouldClearRetryOnUsernameChange', () => {
  it('clears a lockout once the username names another account', () => {
    expect(shouldClearRetryOnUsernameChange(refusal('accountLockedOut', 'alice'), 'alicia')).toBe(true)
    expect(shouldClearRetryOnUsernameChange(refusal('accountLockedOut', 'alice'), '')).toBe(true)
  })

  it('keeps a lockout while the username still names the locked account', () => {
    expect(shouldClearRetryOnUsernameChange(refusal('accountLockedOut', 'alice'), 'alice')).toBe(false)
    expect(shouldClearRetryOnUsernameChange(refusal('accountLockedOut', 'alice'), ' Alice ')).toBe(false)
  })

  it('never clears a rate limit, which is the visitor\'s and not the account\'s', () => {
    expect(shouldClearRetryOnUsernameChange(refusal('tooManyRequests', 'alice'), 'bob')).toBe(false)
  })

  it('does nothing with no refusal, or one that names no username', () => {
    expect(shouldClearRetryOnUsernameChange(null, 'bob')).toBe(false)
    expect(shouldClearRetryOnUsernameChange(refusal('accountLockedOut'), 'bob')).toBe(false)
  })
})
