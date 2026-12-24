'use client'

import { useTranslation } from '@/i18n'
import { apiErrorAlert, confirmDeleteAlert, successToast } from '@/lib/utils'
import { SettingName, useSettingDeleteMutation } from '@/store/api/settings'

/**
 * The Reset to defaults action of one setting card: confirms, removes the site's overrides, and hands over to `onReset` - which refetches and remounts
 * the card - once the API has accepted it. A refusal is shown in an alert and leaves the card as it is.
 * `confirmText` replaces the confirmation's text for a card whose reset does more than change a value.
 */
export const useSettingReset = (name: SettingName, settingTitle: string, onReset: () => Promise<void>, confirmText?: string) => {
  const { t } = useTranslation()
  const [deleteSetting, { isLoading: isResetting }] = useSettingDeleteMutation()

  const reset = async () => {
    const confirmed = await confirmDeleteAlert({
      titleText: t('page.settings.resetTitle', { setting: settingTitle }) || `Reset ${settingTitle} settings?`,
      text: confirmText ?? (t('page.settings.resetConfirm', { setting: settingTitle }) || `The site's own ${settingTitle} settings will be removed, and the defaults will apply instead.`),
      confirmButtonText: t('page.settings.resetConfirmButton') || 'Yes, reset',
    })
    if (!confirmed.isConfirmed) return

    const result = await deleteSetting({ name })
    if (result.error) {
      apiErrorAlert(result.error)
      return
    }

    successToast.fire({ text: t('page.settings.resetSuccess', { setting: settingTitle }) || `${settingTitle} settings reset to defaults` })
    await onReset()
  }

  return { reset, isResetting }
}
