'use client'

import { useState } from 'react'
import * as Yup from 'yup'
import { Form, Formik, FormikHelpers } from 'formik'
import { useTranslation } from '@/i18n'
import { Badge } from '@/components/ui'
import { successToast } from '@/lib/utils'
import { FilesSettingsDto, SettingName, SettingSource, toFilesSettings, useSettingUpdateMutation } from '@/store/api/settings'
import { SettingField, SettingsCard } from './settings-card-parts'
import { ExtensionsField, type ExtensionsFieldStatus } from './extensions-field'
import { buildFilesUpdateValues, filesFormValues, FilesFormValues, filesSources, firstRejectedExtension, hasOwnOverride, markerOf, mergePendingExtensions, sameExtensions } from './settings-form'
import { useSettingReset } from './use-setting-reset'

/** Props for the Files card: the resolved setting, the layer being edited, and whether it may be. */
interface FilesSettingsCardProps {
  settings: FilesSettingsDto
  ownSource: SettingSource
  canUpdate: boolean
  onReset: () => Promise<void>
}

/** The add row already refuses a bad entry; this holds the list to the same rules on submit. An empty list is allowed. */
const createValidationSchema = (t: (key: string, params?: Record<string, string | number>) => string) =>
  Yup.object().shape({
    allowedExtensions: Yup.array()
      .of(Yup.string().required())
      .test('extensions', (value, context) => {
        const rejected = firstRejectedExtension(value ?? [])
        if (!rejected) return true
        const ext = rejected.extension
        return context.createError({
          message:
            rejected.problem === 'denied'
              ? t('page.settings.files.denied', { ext }) || `“${ext}” can never be allowed, because browsers can run it as a page or script.`
              : t('page.settings.files.invalid', { ext }) || `“${ext}” is not a valid extension. Use letters and digits only.`,
        })
      }),
  })

/**
 * The `Files` setting: which file types may be uploaded. The list is one property, so this scope's
 * override replaces the inherited list whole; an empty list is accepted and refuses every upload.
 * Types a browser or the operating system can run are on a fixed deny list no override can lift.
 */
export const FilesSettingsCard = ({ settings: initialSettings, ownSource, canUpdate, onReset }: FilesSettingsCardProps) => {
  const { t } = useTranslation()
  const title = t('page.settings.files.title') || 'Files'
  // What the card shows as resolved: the load it mounted with, then each save's answer.
  const [settings, setSettings] = useState(initialSettings)
  const [updateSetting, { isLoading: isSaving, error: saveError, reset: clearSaveError }] = useSettingUpdateMutation()
  const { reset, isResetting } = useSettingReset(SettingName.Files, title, ownSource, onReset)
  const validationSchema = createValidationSchema(t)

  const id = 'setting-files-allowedExtensions'

  // Save adds what is still in the add box first, and stops - with the box's refusals shown - if any is refused.
  const onSubmit = async (values: FilesFormValues, { resetForm, setFieldValue, setStatus }: FormikHelpers<FilesFormValues>) => {
    const merged = mergePendingExtensions(values)
    if (!merged.ok) {
      await setFieldValue('allowedExtensions', merged.allowedExtensions, false)
      await setFieldValue('pendingExtensions', merged.remainder, false)
      setStatus({ rejectedExtensions: merged.rejected } satisfies ExtensionsFieldStatus)
      document.getElementById(id)?.focus()
      return
    }

    const result = await updateSetting({
      name: SettingName.Files,
      values: buildFilesUpdateValues(settings, filesFormValues(settings), { ...values, allowedExtensions: merged.allowedExtensions }, ownSource),
    })
    if (result.error) return

    const next = toFilesSettings(result.data) ?? settings
    setSettings(next)
    resetForm({ values: filesFormValues(next) })
    successToast.fire({ text: t('page.settings.saveSuccess', { setting: title }) || `${title} settings saved` })
  }

  return (
    <Formik<FilesFormValues> initialValues={filesFormValues(initialSettings)} validationSchema={validationSchema} onSubmit={onSubmit}>
      {({ values, initialValues, dirty, resetForm }) => {
        const count = values.allowedExtensions.length
        return (
          <Form noValidate>
            <SettingsCard
              title={title}
              description={t('page.settings.files.description') || 'Which file types can be uploaded. Anything not listed is refused.'}
              isCustomized={hasOwnOverride(filesSources(settings), ownSource)}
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
              <SettingField
                id={id}
                labelId={`${id}-label`}
                label={t('page.settings.files.allowedExtensions') || 'Allowed file types'}
                marker={markerOf(settings.allowedExtensions.source, ownSource)}
                changed={!sameExtensions(values.allowedExtensions, initialValues.allowedExtensions)}
                extraBadges={
                  <Badge variant="secondary" type="outline">
                    {t('page.settings.files.count', { count }) || `Types: ${count}`}
                  </Badge>
                }
              >
                <ExtensionsField name="allowedExtensions" pendingName="pendingExtensions" id={id} labelId={`${id}-label`} canUpdate={canUpdate} />
              </SettingField>
            </SettingsCard>
          </Form>
        )
      }}
    </Formik>
  )
}
