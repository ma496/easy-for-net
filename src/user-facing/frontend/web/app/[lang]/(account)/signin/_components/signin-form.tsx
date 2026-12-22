'use client'
import * as Yup from 'yup'
import { useTranslation } from '@/i18n'
import { Formik, Form, useFormikContext } from 'formik'
import { FormInput, FormPasswordInput } from '@/components/ui/form'
import { User, Lock, AlertCircle, Clock } from 'lucide-react'
import { useState, useEffect, useCallback } from 'react'
import { useSearchParams } from 'next/navigation'
import { useTokenMutation, useLazyGetUserInfoQuery, useResendVerifyEmailMutation } from '@/store/api/identity'
import { Button, LocalizedLink } from '@/components/ui'
import { useLocalizedRouter, useRetryCountdown, retryWait } from '@/hooks'
import { apiErrorAlert, cn, getErrorCode, getErrorReason, getRetryAfterSeconds, isAllowed, successToast } from '@/lib/utils'
import { enterSignedIn, resolveSigninLanding } from '@/lib/utils/redirect'
import { Allow } from '@/allow'
import { shouldClearRetryOnUsernameChange, type SigninRetry } from './signin-retry'

/** Props for the inline notice that says a sign-in was refused for now. */
interface SigninRetryNoticeProps {
  title: string
  message: string
}

/** The inline warning shown in the form while a sign-in is refused for now; the countdown is on the submit button. */
const SigninRetryNotice = ({ title, message }: SigninRetryNoticeProps) => (
  <div role="alert" className="flex items-start gap-3 rounded-lg border border-warning/30 bg-warning/10 p-4 text-sm">
    <Clock className="mt-0.5 size-4 shrink-0 text-warning" />
    <div className="min-w-0 flex-1 space-y-1">
      <p className="font-semibold text-foreground">{title}</p>
      <p className="text-foreground/80 wrap-break-word">{message}</p>
    </div>
  </div>
)

/** Props for the watcher that ends a lockout notice once the username names another account. */
interface RetryUsernameWatchProps {
  retry: SigninRetry | null
  onClear: () => void
}

/**
 * Renders nothing: watches the form's username and ends the refusal on screen when editing it names
 * another account (`shouldClearRetryOnUsernameChange`). Lives inside Formik to read its values.
 */
const RetryUsernameWatch = ({ retry, onClear }: RetryUsernameWatchProps) => {
  const { values } = useFormikContext<{ username: string }>()
  const username = values.username

  useEffect(() => {
    if (shouldClearRetryOnUsernameChange(retry, username)) onClear()
  }, [retry, username, onClear])

  return null
}

/**
 * Interactive client-side form that authenticates a user with username/password and sends them on: to
 * the `redirect` they were sent here with, else to the admin dashboard when they may open it, else to the
 * home page. Manages a verification-message sub-state with a resend-email countdown for accounts whose
 * email is not yet verified, and a rate-limit or lockout refusal (429) shown inline, the submit button counting down
 * its `Retry-After` until it may be tried again. The "Don't have an account?" link to sign-up shows only while the site has
 * sign-up open, as the route asked the API on the server.
 */
export const SigninForm = ({ isSignupEnabled = true }: { isSignupEnabled?: boolean }) => {
  const router = useLocalizedRouter()
  const { t } = useTranslation()
  const searchParams = useSearchParams()
  const redirectTo = searchParams.get('redirect')

  const validationSchema = Yup.object().shape({
    username: Yup.string()
      .required(t('validation.required') || 'Field is required')
      .min(3, t('validation.minLength', { min: 3 }) || `Field must be at least ${3} characters`)
      .max(50, t('validation.maxLength', { max: 50 }) || `Field must not exceed ${50} characters`),
    password: Yup.string()
      .required(t('validation.required') || 'Field is required')
      .min(8, t('validation.minLength', { min: 8 }) || `Field must be at least ${8} characters`)
      .max(50, t('validation.maxLength', { max: 50 }) || `Field must not exceed ${50} characters`),
  })

  type SigninFormValues = Yup.InferType<typeof validationSchema>

  const [tokenApi, { isLoading: isTokenLoading }] = useTokenMutation()
  const [getUserInfo, { isLoading: isLoadingUserInfo }] = useLazyGetUserInfoQuery()
  const [resendVerifyEmailApi, { isLoading: isResending }] = useResendVerifyEmailMutation()

  const [showResendLink, setShowResendLink] = useState(false)
  const [registeredEmail, setRegisteredEmail] = useState('')
  const [countdown, setCountdown] = useState(0)
  const [isEntering, setIsEntering] = useState(false)
  const [retry, setRetry] = useState<SigninRetry | null>(null)
  const [retryAnnouncement, setRetryAnnouncement] = useState('')
  const { secondsLeft, start: startRetryCountdown, stop: stopRetryCountdown } = useRetryCountdown(() => {
    setRetry(null)
    setRetryAnnouncement(t('page.auth.signin.retryReady') || 'You can try signing in again.')
  })
  const clearRetry = useCallback(() => {
    setRetry(null)
    stopRetryCountdown()
  }, [stopRetryCountdown])

  useEffect(() => {
    let timer: NodeJS.Timeout
    if (countdown > 0) {
      timer = setInterval(() => {
        setCountdown((prev) => prev - 1)
      }, 1000)
    }
    return () => {
      if (timer) clearInterval(timer)
    }
  }, [countdown])

  const submitForm = async (values: SigninFormValues) => {
    // A new attempt clears the last refusal; another refusal puts its own notice back.
    setRetry(null)
    stopRetryCountdown()
    setRetryAnnouncement('')

    const tokenRes = await tokenApi(values)
    if (tokenRes.error) {
      const code = getErrorCode(tokenRes.error)
      if ('status' in tokenRes.error && tokenRes.error.status === 429) {
        // Refused for now: shown inline, in place of any other notice, with the wait on the button.
        const seconds = getRetryAfterSeconds(tokenRes.error)
        setShowResendLink(false)
        const isLockedOut = code === 'accountLockedOut'
        setRetry({
          code: isLockedOut ? 'accountLockedOut' : 'tooManyRequests',
          message:
            getErrorReason(tokenRes.error) ||
            (isLockedOut
              ? t('error.server.accountLockedOut') || 'This account is temporarily locked after too many failed sign-in attempts. You can also reset your password to unlock it.'
              : t('error.429.message') || 'Too many requests. Please wait a moment and try again.'),
          until: seconds === null ? null : startRetryCountdown(seconds),
          username: values.username,
        })
        return
      }
      if (code === 'emailNotVerified') {
        setRegisteredEmail(values.username)
        setShowResendLink(true)
        return
      }
      apiErrorAlert(tokenRes.error)
      return
    }

    const userInfoRes = await getUserInfo()
    if (userInfoRes.error) {
      apiErrorAlert(userInfoRes.error)
      return
    }
    if (userInfoRes.data) {
      const canAccessAdmin = isAllowed({ user: userInfoRes.data, isAuthenticated: true }, [Allow.Admin_Access])
      const landing = resolveSigninLanding(redirectTo, canAccessAdmin)

      // A full page load, never `router.push`: see `enterSignedIn`. The new document also re-fetches
      // the root layout's texts and languages, and reads the account
      // info for its own store. The form stays busy until the browser leaves, so it cannot be sent twice.
      setIsEntering(true)
      enterSignedIn(router.localize(landing))
    }
  }

  /** The submit button's label while a refusal's wait runs: minutes from a minute on, seconds below. */
  const retryLabel = (seconds: number): string => {
    const wait = retryWait(seconds)
    return wait.unit === 'minutes'
      ? t('page.auth.signin.retryInMinutes', { minutes: wait.value }) || `Try again in ${wait.value} min`
      : t('page.auth.signin.retryInSeconds', { seconds: wait.value }) || `Try again in ${wait.value}s`
  }

  const handleResendEmail = async () => {
    if (countdown > 0 || isResending) return

    const response = await resendVerifyEmailApi({ emailOrUsername: registeredEmail })
    if (response.error) {
      apiErrorAlert(response.error)
      return
    }
    successToast.fire({
      text: t('page.verifyEmail.resendSuccess') || 'Verification email has been resent.',
    })
    setCountdown(15)
  }

  return (
    <>
      <div className="mb-8">
        <h1 className="text-2xl font-semibold tracking-tight wrap-break-word text-foreground">{t('page.auth.signin.title') || 'Sign In'}</h1>
        <p className="mt-1.5 text-sm wrap-break-word text-muted-foreground">{t('page.auth.signin.description') || 'Enter your credentials to sign in'}</p>
      </div>

      <Formik initialValues={{ username: '', password: '' }} validationSchema={validationSchema} onSubmit={submitForm}>
        {() => (
          <Form className="space-y-5">
            <FormInput
              label={t('form.label.username') || 'Username'}
              name="username"
              placeholder={t('form.placeholder.username') || 'Enter username'}
              icon={<User size={16} />}
              autoFocus={true}
              required={true}
            />
            <FormPasswordInput
              label={t('form.label.password') || 'Password'}
              name="password"
              placeholder={t('form.placeholder.password') || 'Enter password'}
              icon={<Lock size={16} />}
              required={true}
            />

            <RetryUsernameWatch retry={retry} onClear={clearRetry} />
            {retry && (
              <SigninRetryNotice
                title={retry.code === 'accountLockedOut' ? t('page.auth.signin.lockedOutTitle') || 'Account temporarily locked' : t('page.auth.signin.tooManyRequestsTitle') || 'Too many attempts'}
                message={retry.message}
              />
            )}

            {showResendLink && (
              <div role="alert" className="flex items-start gap-3 rounded-lg border border-danger/30 bg-danger/10 p-4 text-sm">
                <AlertCircle className="mt-0.5 size-4 shrink-0 text-danger" />
                <div className="min-w-0 flex-1 space-y-2">
                  <p className="font-semibold text-danger">{t('page.verifyEmail.notVerifiedTitle') || 'Email Verification Required'}</p>
                  <p className="text-foreground/80">
                    {t('page.verifyEmail.notVerifiedMessage') || 'Your email address is not verified. Please check your inbox for the verification link or click the button below to resend it.'}
                  </p>
                  <Button type="button" variant="outline" size="sm" onClick={handleResendEmail} disabled={countdown > 0 || isResending} isLoading={isResending}>
                    {countdown > 0 ? t('page.verifyEmail.resendWait', { seconds: countdown }) || `Please wait ${countdown}s` : t('page.verifyEmail.resendButton') || 'Resend Verification Email'}
                  </Button>
                </div>
              </div>
            )}

            <div className="flex justify-end">
              <LocalizedLink href="/forget-password" className="text-sm font-medium text-primary hover:underline">
                {t('page.auth.signin.forgotPassword') || 'Forgot Password?'}
              </LocalizedLink>
            </div>

            <Button
              type="submit"
              size="lg"
              // While the wait runs, the label is the only place the remaining time appears: a neutral button
              // at full opacity keeps it readable, where the default disabled fade would not.
              variant={secondsLeft > 0 ? 'secondary' : 'default'}
              className={cn('w-full tabular-nums', secondsLeft > 0 && 'disabled:cursor-not-allowed disabled:opacity-100')}
              isLoading={isTokenLoading || isLoadingUserInfo || isEntering}
              disabled={isEntering || secondsLeft > 0}
            >
              {secondsLeft > 0 ? retryLabel(secondsLeft) : t('page.auth.signin.button') || 'Sign In'}
            </Button>
            <p className="sr-only" aria-live="polite">
              {retryAnnouncement}
            </p>

            {isSignupEnabled && (
              <p className="text-center text-sm text-muted-foreground">
                {t('page.auth.signin.noAccount') || "Don't have an account?"}{' '}
                <LocalizedLink href="/signup" className="font-medium text-primary hover:underline">
                  {t('page.auth.signin.signupLink') || 'Sign Up'}
                </LocalizedLink>
              </p>
            )}
          </Form>
        )}
      </Formik>
    </>
  )
}
