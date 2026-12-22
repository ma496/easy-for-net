'use client'

import { useConfirmEmailChangeMutation } from '@/store/api/identity'
import { useSearchParams } from 'next/navigation'
import { useEffect, useState, useRef } from 'react'
import { useTranslation } from '@/i18n'
import { useLocalizedRouter } from '@/hooks'
import { LocalizedLink } from '@/components/ui'
import { useAppDispatch } from '@/store/hooks'
import { signout } from '@/store/slices'
import { leaveSignedOut } from '@/store/leave-signed-out'
import { accountPath } from '@/lib/paths'
import { Loader2, CheckCircle, XCircle } from 'lucide-react'
import { confirmEmailChangeFailure, type ConfirmEmailChangeFailure } from './confirm-email-change-failure'

/**
 * Interactive client-side view the change-of-email link opens: reads the token from the URL, confirms the change, and shows a
 * confirming spinner, the success state, or why the link was refused. A confirmed change revokes every session of the account,
 * this browser's included, so success also clears the local session and signing in again goes through a full page load.
 */
export const ConfirmEmailChangeView = () => {
  const searchParams = useSearchParams()
  const token = searchParams.get('token')
  const { t } = useTranslation()
  const router = useLocalizedRouter()
  const dispatch = useAppDispatch()

  const [confirmEmailChange] = useConfirmEmailChangeMutation()
  const [status, setStatus] = useState<'confirming' | 'success' | 'error'>('confirming')
  const [failure, setFailure] = useState<ConfirmEmailChangeFailure>('invalidLink')
  const effectRan = useRef(false)

  useEffect(() => {
    if (effectRan.current) return

    if (token) {
      effectRan.current = true
      confirmEmailChange({ token }).then((result) => {
        if (result.error) {
          setFailure(confirmEmailChangeFailure(result.error))
          setStatus('error')
          return
        }
        // The API has revoked every session of the account; the signed-in UI this browser may hold is stale.
        dispatch(signout())
        setStatus('success')
      })
    } else {
      // eslint-disable-next-line react-hooks/set-state-in-effect
      setStatus('error')
    }
  }, [token, confirmEmailChange, dispatch])

  return (
    <div className="flex flex-col items-center py-2 text-center" aria-live="polite">
      {status === 'confirming' && (
        <>
          <div className="mb-5 flex size-12 items-center justify-center rounded-xl bg-primary/10 text-primary">
            <Loader2 className="size-6 animate-spin" />
          </div>
          <h1 className="text-xl font-semibold tracking-tight">{t('page.confirmEmailChange.confirming') || 'Confirming your new email...'}</h1>
        </>
      )}

      {status === 'success' && (
        <>
          <div className="mb-5 flex size-12 items-center justify-center rounded-xl bg-success/10 text-success">
            <CheckCircle className="size-6" />
          </div>
          <h1 className="text-xl font-semibold tracking-tight">{t('page.confirmEmailChange.successTitle') || 'Email changed'}</h1>
          <p className="mt-2 text-sm text-muted-foreground">
            {t('page.confirmEmailChange.successMessage') || "Your email address has been updated. For your security you've been signed out on every device. Sign in with your new address."}
          </p>
          {/* A full page load rather than a link: the new document starts with a fresh store, so nothing of the revoked session survives. */}
          <button type="button" className="btn btn-primary btn-lg mt-6 w-full" onClick={() => leaveSignedOut(router.localize('/signin'))}>
            {t('page.confirmEmailChange.buttonSignin') || 'Sign in'}
          </button>
        </>
      )}

      {status === 'error' && (
        <>
          <div className="mb-5 flex size-12 items-center justify-center rounded-xl bg-danger/10 text-danger">
            <XCircle className="size-6" />
          </div>
          <h1 className="text-xl font-semibold tracking-tight">{t('page.confirmEmailChange.failedTitle') || "Couldn't change your email"}</h1>
          <p className="mt-2 text-sm text-muted-foreground">
            {failure === 'emailTaken'
              ? t('page.confirmEmailChange.emailTaken') || 'That address is now used by another account. Choose a different address from your profile.'
              : t('page.confirmEmailChange.failedMessage') || 'This link is invalid, has expired or has already been used. Request a new one from your profile.'}
          </p>
          <div className="mt-6 flex w-full flex-col gap-2">
            <LocalizedLink href={accountPath('/profile')} className="btn btn-secondary btn-lg w-full">
              {t('page.confirmEmailChange.buttonProfile') || 'Go to profile'}
            </LocalizedLink>
            <LocalizedLink href="/signin" className="text-sm font-medium text-primary hover:underline">
              {t('page.auth.signin.backToSignin') || 'Back to Sign In'}
            </LocalizedLink>
          </div>
        </>
      )}
    </div>
  )
}
