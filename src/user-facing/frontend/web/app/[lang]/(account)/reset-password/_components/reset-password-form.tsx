'use client'
import * as Yup from 'yup'
import { useTranslation } from '@/i18n'
import { useSearchParams } from 'next/navigation'
import { useLocalizedRouter } from '@/hooks'
import { useResetPasswordMutation } from '@/store/api/identity'
import { Form, Formik } from 'formik'
import { Button, LocalizedLink } from '@/components/ui'
import { FormPasswordInput } from '@/components/ui/form'
import { Lock } from 'lucide-react'
import { apiErrorAlert, errorAlert, successAlert } from '@/lib/utils'

/**
 * Builds a Yup validation schema for the reset-password form using the supplied translation function for error messages.
 */
const createValidationSchema = (t: (key: string, params?: Record<string, string | number>) => string) => {
  return Yup.object().shape({
    password: Yup.string()
      .required(t('validation.required') || 'Field is required')
      .min(8, t('validation.minLength', { min: 8 }) || `Field must be at least ${8} characters`)
      .max(50, t('validation.maxLength', { max: 50 }) || `Field must not exceed ${50} characters`),
    confirmPassword: Yup.string()
      .required(t('validation.required') || 'Field is required')
      .oneOf([Yup.ref('password')], t('validation.mustMatch', { otherField: t('form.label.newPassword') || 'New Password' }) || `Field must match with ${t('form.label.newPassword') || 'New Password'}`),
  })
}

/**
 * Interactive client-side form that completes a password reset using the token from the URL query string.
 * Validates the new password/confirmation, calls the reset API, and redirects to the sign-in page on success.
 */
export const ResetPasswordForm = () => {
  const { t } = useTranslation()
  const validationSchema = createValidationSchema(t)
  type ResetPasswordFormValues = Yup.InferType<typeof validationSchema>
  const [resetPassword, { isLoading: isResettingPassword }] = useResetPasswordMutation()
  const router = useLocalizedRouter()
  const searchParams = useSearchParams()
  const token = searchParams.get('token')

  const onSubmit = async (data: ResetPasswordFormValues) => {
    if (!token) {
      errorAlert({
        text: t('error.server.invalidToken') || 'Invalid token',
      })
      return
    }

    const result = await resetPassword({
      token,
      password: data.password,
    })

    if (result.error) {
      apiErrorAlert(result.error)
      return
    }

    successAlert({
      titleText: t('page.auth.resetPassword.success') || 'Password reset successfully',
      text: t('page.auth.resetPassword.hasBeenReset') || 'Your password has been reset successfully',
    })
    router.push('/signin')
  }

  return (
    <Formik
      initialValues={{
        password: '',
        confirmPassword: '',
      }}
      validationSchema={validationSchema}
      onSubmit={onSubmit}
    >
      {() => (
        <Form noValidate className="space-y-5">
          <FormPasswordInput name="password" label={t('form.label.newPassword') || 'New Password'} placeholder={t('form.placeholder.newPassword') || 'Enter new password'} icon={<Lock size={16} />} autoFocus={true} required={true} />
          <FormPasswordInput name="confirmPassword" label={t('form.label.confirmPassword') || 'Confirm Password'} placeholder={t('form.placeholder.confirmPassword') || 'Enter confirm password'} icon={<Lock size={16} />} required={true} />
          <Button type="submit" size="lg" className="w-full" isLoading={isResettingPassword}>
            {t('page.auth.resetPassword.button') || 'Reset Password'}
          </Button>
          <p className="text-center text-sm">
            <LocalizedLink href="/signin" className="font-medium text-primary hover:underline">
              {t('page.auth.signin.backToSignin') || 'Back to Sign In'}
            </LocalizedLink>
          </p>
        </Form>
      )}
    </Formik>
  )
}
