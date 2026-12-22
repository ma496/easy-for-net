'use client'

import { useChangeEmailMutation } from '@/store/api/identity'
import { FormInput, FormPasswordInput } from '@/components/ui/form'
import { Button } from '@/components/ui'
import { NODE_MARK, withNode } from '@/components/custom'
import { Lock, Mail, MailCheck } from 'lucide-react'
import * as Yup from 'yup'
import { Formik, Form, type FormikHelpers } from 'formik'
import { useTranslation } from '@/i18n'
import { apiErrorAlert, successToast } from '@/lib/utils'

/** Props for the change-email card: the account's current address and the one a change awaits confirmation on, both from the loaded profile. */
interface ChangeEmailProps {
  email: string
  pendingEmail?: string | null
}

/** Compares two addresses the way the account's email is matched: trimmed and case-insensitive. */
const sameAddress = (a: string | undefined, b: string | undefined) => (a ?? '').trim().toLowerCase() === (b ?? '').trim().toLowerCase()

/**
 * Builds a Yup validation schema for the change-email form using the supplied translation function for error messages.
 */
const createValidationSchema = (t: (key: string, params?: Record<string, string | number>) => string, currentEmail: string) => {
  return Yup.object({
    newEmail: Yup.string()
      .required(t('validation.required') || 'Field is required')
      .email(t('validation.invalidEmail') || 'Invalid email')
      .test('differs-from-current', t('page.profile.changeEmail.sameAsCurrent') || 'This is already your email address.', (value) => !sameAddress(value, currentEmail)),
    currentPassword: Yup.string().required(t('validation.required') || 'Field is required'),
  })
}

/**
 * Interactive client-side card that lets the signed-in user move their account to another email address. The change takes effect only once
 * the link mailed to the new address is opened, so the card shows a pending notice from the profile until then; submitting again resends it.
 */
export const ChangeEmail = ({ email, pendingEmail }: ChangeEmailProps) => {
  const [changeEmail, { isLoading }] = useChangeEmailMutation()
  const { t } = useTranslation()

  const validationSchema = createValidationSchema(t, email)
  type ChangeEmailFormValues = Yup.InferType<typeof validationSchema>

  const handleSubmit = async (values: ChangeEmailFormValues, { resetForm, setFieldValue, setFieldTouched }: FormikHelpers<ChangeEmailFormValues>) => {
    const newEmail = values.newEmail.trim()
    const result = await changeEmail({ newEmail, currentPassword: values.currentPassword })

    if (result.error) {
      apiErrorAlert(result.error)
      // Keep the address the user typed; the password is asked for again.
      await setFieldValue('currentPassword', '', false)
      await setFieldTouched('currentPassword', false, false)
      return
    }

    // The mutation refetches the profile, whose pendingEmail then shows the notice below.
    resetForm()
    successToast.fire({
      text: t('page.profile.changeEmail.sent', { email: newEmail }) || `Check ${newEmail} for a confirmation link.`,
    })
  }

  return (
    <Formik initialValues={{ newEmail: '', currentPassword: '' }} validationSchema={validationSchema} onSubmit={handleSubmit}>
      <Form noValidate className="mt-6 rounded-xl border border-border bg-surface shadow-xs">
        <div className="border-b border-border p-5 sm:p-6">
          <h2 className="text-base font-semibold text-foreground">{t('page.profile.changeEmail.title') || 'Email address'}</h2>
          <p className="mt-1 text-sm break-all text-muted-foreground">{withNode(t('page.profile.changeEmail.current', { email: NODE_MARK }) || `Current: ${NODE_MARK}`, <bdi>{email}</bdi>)}</p>
        </div>

        {pendingEmail && (
          <div className="mx-5 mt-5 flex gap-2 rounded-lg border border-warning/30 bg-warning/10 p-3 text-sm sm:mx-6" role="status">
            <MailCheck className="mt-0.5 size-4 shrink-0 text-warning" aria-hidden="true" />
            <div className="min-w-0">
              <p className="break-words text-foreground">
                {withNode(
                  t('page.profile.changeEmail.pending', { email: NODE_MARK }) ||
                    `Confirmation sent to ${NODE_MARK}. Open the link in that inbox to finish the change. Until then, keep signing in with your current address.`,
                  <bdi className="font-medium break-all">{pendingEmail}</bdi>,
                )}
              </p>
              <p className="mt-1 text-muted-foreground">{t('page.profile.changeEmail.resendHint') || "Didn't get it? Submit the form again to resend."}</p>
            </div>
          </div>
        )}

        <div className="grid gap-5 p-5 sm:grid-cols-2 sm:p-6">
          <FormInput
            label={t('form.label.newEmail') || 'New Email'}
            name="newEmail"
            type="email"
            placeholder={t('form.placeholder.newEmail') || 'Enter new email'}
            icon={<Mail size={16} />}
            autoComplete="email"
            required={true}
            disabled={isLoading}
          />
          <FormPasswordInput
            label={t('form.label.currentPassword') || 'Current Password'}
            name="currentPassword"
            placeholder={t('form.placeholder.currentPassword') || 'Enter current password'}
            icon={<Lock size={16} />}
            autoComplete="current-password"
            required={true}
            disabled={isLoading}
          />
        </div>

        <div className="flex flex-col-reverse gap-2 rounded-b-xl border-t border-border bg-surface-2/50 px-5 py-4 sm:flex-row sm:justify-end sm:px-6">
          <Button type="submit" isLoading={isLoading}>
            {t('page.profile.changeEmail.submit') || 'Send confirmation link'}
          </Button>
        </div>
      </Form>
    </Formik>
  )
}
