'use client'

import { useState } from 'react'
import { Form, Formik, FormikHelpers } from 'formik'
import * as Yup from 'yup'
import { useTranslation } from '@/i18n'
import { FormInput } from '@/components/ui/form'
import { successToast } from '@/lib/utils'
import { AuditLogSettingsDto, SettingName, SettingSource, toAuditLogSettings, useSettingUpdateMutation } from '@/store/api/settings'
import { SettingField, SettingsCard } from './settings-card-parts'
import { auditLogFormValues, AuditLogFormValues, auditLogSources, buildAuditLogUpdateValues, hasOwnOverride, isValidRetentionDays, markerOf, MAX_RETENTION_DAYS, MIN_RETENTION_DAYS } from './settings-form'
import { useSettingReset } from './use-setting-reset'

/** Props for the Audit log card: the resolved setting, the layer being edited, and whether it may be. */
interface AuditLogSettingsCardProps {
  settings: AuditLogSettingsDto
  ownSource: SettingSource
  canUpdate: boolean
  onReset: () => Promise<void>
}

const createValidationSchema = (t: ReturnType<typeof useTranslation>['t']) =>
  Yup.object().shape({
    retentionDays: Yup.mixed<number | ''>().test('retentionDays', t('page.settings.auditLog.retentionDaysInvalid') || 'Enter a whole number between 30 and 3650', (value) => isValidRetentionDays(value)),
  })

/**
 * The `AuditLog` setting: how many days an audit entry is kept before the daily job deletes it for good.
 * Rendered in platform scope alone, since a tenant can neither see nor override it.
 */
export const AuditLogSettingsCard = ({ settings: initialSettings, ownSource, canUpdate, onReset }: AuditLogSettingsCardProps) => {
  const { t } = useTranslation()
  const title = t('page.settings.auditLog.title') || 'Audit log'
  // What the card shows as resolved: the load it mounted with, then each save's answer.
  const [settings, setSettings] = useState(initialSettings)
  const [updateSetting, { isLoading: isSaving, error: saveError, reset: clearSaveError }] = useSettingUpdateMutation()
  const { reset, isResetting } = useSettingReset(
    SettingName.AuditLog,
    title,
    ownSource,
    onReset,
    t('page.settings.auditLog.resetConfirm') || 'The period set here will be removed, and the default will apply instead. If the default is shorter, entries past it are permanently deleted at the next daily run.',
  )

  const onSubmit = async (values: AuditLogFormValues, { resetForm }: FormikHelpers<AuditLogFormValues>) => {
    const result = await updateSetting({
      name: SettingName.AuditLog,
      values: buildAuditLogUpdateValues(settings, auditLogFormValues(settings), values, ownSource),
    })
    if (result.error) return

    const next = toAuditLogSettings(result.data) ?? settings
    setSettings(next)
    resetForm({ values: auditLogFormValues(next) })
    successToast.fire({ text: t('page.settings.saveSuccess', { setting: title }) || `${title} settings saved` })
  }

  const fieldId = 'setting-auditLog-retentionDays'

  return (
    <Formik<AuditLogFormValues> initialValues={auditLogFormValues(initialSettings)} validationSchema={createValidationSchema(t)} onSubmit={onSubmit}>
      {({ values, initialValues, dirty, resetForm }) => (
        <Form noValidate>
          <SettingsCard
            title={title}
            description={t('page.settings.auditLog.description') || 'How long the record of who changed what, and of every sign-in, is kept. Applies to the platform and every tenant.'}
            isCustomized={hasOwnOverride(auditLogSources(settings), ownSource)}
            canUpdate={canUpdate}
            dirty={dirty}
            isSaving={isSaving}
            isResetting={isResetting}
            saveError={saveError}
            onReset={reset}
            onDiscard={() => {
              resetForm()
              clearSaveError()
            }}
          >
            <div className="grid grid-cols-1 gap-4 sm:grid-cols-2">
              <SettingField
                id={fieldId}
                label={t('page.settings.auditLog.retentionDays') || 'Keep entries for (days)'}
                marker={markerOf(settings.retentionDays.source, ownSource)}
                changed={values.retentionDays !== initialValues.retentionDays}
              >
                <FormInput
                  id={fieldId}
                  name="retentionDays"
                  type="number"
                  inputMode="numeric"
                  min={MIN_RETENTION_DAYS}
                  max={MAX_RETENTION_DAYS}
                  step={1}
                  dir="ltr"
                  disabled={!canUpdate}
                  hint={t('page.settings.auditLog.retentionDaysHelp') || 'Older entries are permanently deleted once a day. If you shorten this, entries past the new limit are deleted at the next daily run.'}
                />
              </SettingField>
            </div>
          </SettingsCard>
        </Form>
      )}
    </Formik>
  )
}
