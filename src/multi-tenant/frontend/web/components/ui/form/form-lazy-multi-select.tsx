'use client'

import { useState, useRef, useCallback, useId } from 'react'
import { useField, useFormikContext } from 'formik'
import { cn } from '@/lib/utils'
import { ChevronDown } from 'lucide-react'
import { useTranslation } from '@/i18n'
import type { ListRequestDto } from '@/store/api'
import type { LazyFieldProps } from './lazy-field-props'
import { LazySelectPanel } from './lazy-select-panel'
import { MultiSelectField } from './select-controls'
import { useOptionLoader } from './use-option-loader'

/** Props for the Formik-aware FormLazyMultiSelect, a multi-select that fetches pages of options on demand via a RTK Query lazy hook and binds the selected value array to a form field. */
interface FormLazyMultiSelectProps<TItem, TRequest extends ListRequestDto<string>> extends LazyFieldProps<TItem, TRequest> {
  selectedItemIds?: string[]
}

/**
 * FormLazyMultiSelect is a client component that combines a Formik-bound array field with debounced, server-paginated option fetching, infinite scroll, and the ability to fetch the labels of pre-selected items that are not in the current page.
 */
export const FormLazyMultiSelect = <TItem, TRequest extends ListRequestDto<string>>({
  label,
  name,
  id,
  useLazyQuery,
  getLabel,
  getValue,
  isDisabled,
  selectedItemIds,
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
}: FormLazyMultiSelectProps<TItem, TRequest>) => {
  const { t } = useTranslation()
  const placeholder = placeholderProp ?? (t('common.selectPlaceholder') || 'Select…')
  const [field, meta, helpers] = useField(name)
  const { submitCount } = useFormikContext()
  const isDirty = (Array.isArray(meta.initialValue) && Array.isArray(meta.value))
    ? JSON.stringify(meta.initialValue) !== JSON.stringify(meta.value)
    : meta.initialValue !== meta.value
  const hasError = (isDirty || submitCount > 0) && meta.error
  const [open, setOpen] = useState(false)
  const containerRef = useRef<HTMLDivElement>(null)
  const triggerRef = useRef<HTMLDivElement>(null)
  const buttonRef = useRef<HTMLButtonElement>(null)
  const generatedId = useId()
  const controlId = id ?? generatedId
  const values: string[] = Array.isArray(field.value) ? field.value : []
  const loader = useOptionLoader<TItem, TRequest>({
    useLazyQuery,
    getLabel,
    getValue,
    isDisabled,
    pageSize,
    filters,
    // A value taken out again needs no lookup.
    selectedIds: selectedItemIds?.filter((value) => values.includes(value)),
  })

  const handleClose = useCallback(() => setOpen(false), [])

  const isSelected = (val: string) => values.includes(val)

  const handleSelect = (value: string) => {
    helpers.setValue(isSelected(value) ? values.filter((v) => v !== value) : [...values, value]).finally(() => helpers.setTouched(true))
    // With a single option there is nothing else to pick, so the panel closes instead of waiting for an outside click.
    // Only the unsearched, fully loaded list counts: a search that narrows to one match still leaves others to pick.
    if (!loader.searched && !loader.hasMore && loader.options.length === 1) setOpen(false)
  }

  const handleClear = () => {
    helpers.setValue([])
    loader.setSearch('')
  }

  // The selected options in the order they were picked; a value whose label has not loaded is left out.
  const selectedOptions = values.flatMap((value) => {
    const label = loader.labels.get(value)
    return label === undefined ? [] : [{ value, label }]
  })

  return (
    <div className={cn('min-w-0', className, (isDirty || submitCount > 0) && hasError && 'has-error')} ref={containerRef}>
      {label && (
        <label htmlFor={controlId} className="form-label">
          {label}
          {required && <span className="ms-1 text-danger">*</span>}
        </label>
      )}
      <div className={cn('relative text-muted-foreground', 'custom-select')} ref={triggerRef}>
        <MultiSelectField
          id={controlId}
          label={label}
          selected={selectedOptions}
          hasValue={(field.value?.length ?? 0) > 0}
          placeholder={placeholder}
          icon={icon}
          chevron={<ChevronDown className={cn('h-4 w-4 transition-transform', open && 'rotate-180')} />}
          disabled={disabled}
          size={size}
          quietWhenEmpty
          buttonRef={buttonRef}
          onToggle={() => setOpen((v) => !v)}
          onRemove={(option) => handleSelect(option.value)}
          onClear={handleClear}
        />
        <LazySelectPanel
          loader={loader}
          name={name}
          controlId={controlId}
          open={open}
          onClose={handleClose}
          containerRef={containerRef}
          anchorRef={triggerRef}
          searchable={searchable}
          maxVisibleItems={maxVisibleItems}
          multiple
          isSelected={isSelected}
          onSelect={handleSelect}
        />
      </div>
      {showValidation && (isDirty || submitCount > 0) && hasError && <div className="mt-1.5 text-xs font-medium text-danger">{meta.error}</div>}
    </div>
  )
}
