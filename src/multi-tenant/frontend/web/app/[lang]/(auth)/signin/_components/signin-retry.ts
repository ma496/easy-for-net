/**
 * A sign-in the API refused for now (429): which refusal, the message it sent, when the wait ends
 * (`null` when it named none), and the username it was for.
 */
export interface SigninRetry {
  code: 'tooManyRequests' | 'accountLockedOut'
  message: string
  until: number | null
  username?: string
}

/** A username as the API compares it: surrounding spaces and letter case do not name another account. */
const sameAccount = (a: string, b: string): boolean => a.trim().toUpperCase() === b.trim().toUpperCase()

/**
 * Whether editing the username field ends the refusal on screen. A lockout belongs to one account, so
 * naming another one may be tried at once; a rate limit belongs to the visitor, whatever they type,
 * so it stays until its wait is over or the form is sent again.
 */
export const shouldClearRetryOnUsernameChange = (retry: SigninRetry | null, username: string): boolean =>
  retry?.code === 'accountLockedOut' && retry.username !== undefined && !sameAccount(retry.username, username)
