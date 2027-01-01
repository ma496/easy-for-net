'use client'

import { useState, useRef, useCallback, useId } from 'react'
import { useField, useFormikContext } from 'formik'
import { cn } from '@/lib/utils'
import { ChevronDown } from 'lucide-react'
import { useTranslation } from '@/i18n'
import type { TypedUseLazyQuery } from '@reduxjs/toolkit/query/react'
import type { ListDto, ListRequestDto } from '@/store/api'
import { LazySelectPanel } from './lazy-select-panel'
import type { OptionFilters } from './option-loader'
import { SelectClearButton, ignoreHeldEnter } from './select-controls'
import { useOptionLoader } from './use-option-loader'

/** Props for the Formik-aware FormLazySelect, a single-select that fetches pages of options on demand via a RTK Query lazy hook and binds the selected value to a form field. */
interface FormLazySelectProps<TItem, TRequest extends ListRequestDto<string>> {
  label?: string
  name: string
  id?: string
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  useLazyQuery: TypedUseLazyQuery<ListDto<TItem>, TRequest, any>
  getLabel: (item: TItem) => string
  getValue: (item: TItem) => string
  isDisabled?: (item: TItem) => boolean
  selectedItemId?: string
  showValidation?: boolean
  className?: string
  icon?: React.ReactNode
  placeholder?: string
  searchable?: boolean
  maxVisibleItems?: number
  disabled?: boolean
  size?: 'default' | 'sm' | 'lg'
  pageSize: number
  /** Extra filters sent with every request. They need no memo: they are compared by content, and a change starts the list over. */
  filters?: OptionFilters<TRequest>
  required?: boolean
}

/**
 * FormLazySelect is a client component that combines a Formik-bound string field with debounced, server-paginated option fetching, infinite scroll, and the ability to fetch the label of a pre-selected item that is not in the current page.
 */
export const FormLazySelect = <TItem, TRequest extends ListRequestDto<string>>({
  label,
  name,
  id,
  useLazyQuery,
  getLabel,
  getValue,
  isDisabled,
  selectedItemId,
  showValidation = true,
  className,
  icon,
  placeholder: placeholderProp,
  searchable = true,
  maxVisibleItems = 5,
  disabled = false,
  size = 'default',
  pageSize,
  filters,
  required = false,
}: FormLazySelectProps<TItem, TRequest>) => {
  const { t } = useTranslation()
  const placeholder = placeholderProp ?? (t('common.selectPlaceholder') || 'Select…')
  const [field, meta, helpers] = useField(name)
  const { submitCount } = useFormikContext()
  const isDirty = meta.initialValue !== meta.value
  const hasError = (isDirty || submitCount > 0) && meta.error
  const [open, setOpen] = useState(false)
  const containerRef = useRef<HTMLDivElement>(null)
  const triggerRef = useRef<HTMLDivElement>(null)
  const buttonRef = useRef<HTMLButtonElement>(null)
  const generatedId = useId()
  const controlId = id ?? generatedId
  const { labels, search, setSearch, loadMore, retry, options, loading, error } = useOptionLoader<TItem, TRequest>({
    useLazyQuery,
    getLabel,
    getValue,
    isDisabled,
    pageSize,
    filters,
    // Another value, or none, needs no lookup: the person picked it from the list.
    selectedIds: selectedItemId && selectedItemId === field.value ? [selectedItemId] : [],
  })

  const handleClose = useCallback(() => setOpen(false), [])

  const isSelected = (val: string) => field.value === val

  const handleSelect = (value: string) => {
    if (field.value !== value) helpers.setValue(value).finally(() => helpers.setTouched(true))
    setOpen(false)
  }

  const handleClear = () => {
    // Back to the empty value the form started with, if it started empty: another one would count as a change
    // and show a required field's error at once.
    helpers.setValue(meta.initialValue ? undefined : meta.initialValue)
    setSearch('')
  }

  const selectedLabel = labels.get(field.value)
  const showClear = !!field.value

  return (
    <div className={cn('min-w-0', className, (isDirty || submitCount > 0) && hasError && 'has-error')} ref={containerRef}>
      {label && (
        <label htmlFor={controlId} className="form-label">
          {label}
          {required && <span className="ms-1 text-danger">*</span>}
        </label>
      )}
      <div className={cn('relative text-muted-foreground', 'custom-select')} ref={triggerRef}>
        <button
          ref={buttonRef}
          type="button"
          className={cn(
            'form-input flex h-auto min-h-9 w-full cursor-pointer flex-wrap items-center gap-1 bg-transparent py-0.5 pe-10 text-start',
            icon && 'ps-10',
            size === 'sm' && 'min-h-8 py-0.5 text-[13px]',
            showClear && 'pe-14',
            size === 'lg' && 'py-1.75 text-base',
            !field.value && 'text-subtle-foreground'
          )
          }
          id={controlId}
          disabled={disabled}
          style={{ backgroundImage: 'none' }}
          onKeyDown={ignoreHeldEnter}
          onClick={() => setOpen((v) => !v)}
        >
          {icon && <span className="pointer-events-none absolute inset-s-3 top-1/2 -translate-y-1/2">{icon}</span>}
          <span className="flex flex-1 items-center truncate">
            {selectedLabel ?? placeholder}
          </span>
          <span className="pointer-events-none absolute inset-e-3 top-1/2 -translate-y-1/2">
            <ChevronDown className={cn('h-4 w-4 transition-transform', open && 'rotate-180')} />
          </span>
        </button>
        {showClear && <SelectClearButton name={label || selectedLabel} disabled={disabled} onClear={handleClear} buttonRef={buttonRef} />}
        <LazySelectPanel
          name={name}
          controlId={controlId}
          open={open}
          onClose={handleClose}
          containerRef={containerRef}
          anchorRef={triggerRef}
          searchable={searchable}
          search={search}
          onSearch={setSearch}
          onLoadMore={loadMore}
          maxVisibleItems={maxVisibleItems}
          options={options}
          loading={loading}
          error={error}
          isSelected={isSelected}
          onSelect={handleSelect}
          onRetry={retry}
        />
      </div>
      {showValidation && (isDirty || submitCount > 0) && hasError && <div className="mt-1.5 text-xs font-medium text-danger">{meta.error}</div>}
    </div>
  )
}
