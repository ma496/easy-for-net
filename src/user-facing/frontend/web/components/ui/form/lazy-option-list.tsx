'use client'

import { RotateCw } from 'lucide-react'
import { useTranslation } from '@/i18n'
import { cn } from '@/lib/utils'
import { ApiErrorMessages, Button, Loader } from '..'
import type { OptionLoaderState } from './option-loader'

/** Props for LazyOptionList. */
export interface LazyOptionListProps extends Pick<OptionLoaderState, 'options' | 'loading' | 'error'> {
  /** Whether several options can be chosen: a selected row then carries a checkbox mark. */
  multiple?: boolean
  isSelected: (value: string) => boolean
  onSelect: (value: string) => void
  onRetry: () => void
}

/**
 * The rows of a lazy select's dropdown panel: the options loaded so far, followed by what is loading or why it failed.
 */
export const LazyOptionList = ({ options, loading, error, multiple, isSelected, onSelect, onRetry }: LazyOptionListProps) => {
  const { t } = useTranslation()

  return (
    <ul className="overflow-hidden">
      {options.map((opt) => (
        <li
          key={opt.value}
          className={cn(
            'mx-1 my-0.5 flex cursor-pointer items-center gap-2 rounded-md px-3 py-1.5 hover:bg-surface-2',
            isSelected(opt.value) && 'bg-primary/10 text-primary',
            opt.disabled && 'pointer-events-none opacity-50',
          )}
          onClick={() => onSelect(opt.value)}
        >
          {multiple && isSelected(opt.value) && <input type="checkbox" checked readOnly className="form-checkbox h-4 w-4 text-primary" />}
          <span className={multiple ? undefined : 'truncate'}>{opt.label}</span>
        </li>
      ))}
      {loading && (
        <li className="flex items-center justify-center px-3 py-3 text-subtle-foreground">
          <Loader />
        </li>
      )}
      {error && (
        <li className="space-y-2 p-2">
          <ApiErrorMessages error={error} className="p-3" />
          <Button type="button" variant="secondary" size="sm" icon={<RotateCw />} onClick={onRetry}>
            {t('common.retry') || 'Retry'}
          </Button>
        </li>
      )}
      {!loading && !error && options.length === 0 && <li className="px-3 py-6 text-center text-sm text-subtle-foreground">{t('common.noOptions') || 'No options'}</li>}
    </ul>
  )
}
