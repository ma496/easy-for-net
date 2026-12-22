import { getErrorCode, type ApiError } from '@/lib/utils/api-error-helpers'

/**
 * Why a confirm-email-change link was refused, as the page tells it: the new address was taken by
 * another account since the change was requested, or the link itself is no good (invalid, expired,
 * already used, or missing its token) - the API's `invalidToken` and `tokenExpired` read the same to
 * the visitor, who requests a new link from the profile either way.
 */
export type ConfirmEmailChangeFailure = 'emailTaken' | 'invalidLink'

/** Maps the confirm-email-change refusal to the message the page shows, by the error code the API sent. */
export const confirmEmailChangeFailure = (error: ApiError): ConfirmEmailChangeFailure => (getErrorCode(error) === 'emailAlreadyExists' ? 'emailTaken' : 'invalidLink')
