'use client'

import { useState, useMemo, useRef, useEffect, useId } from 'react'
import { useField, useFormikContext } from 'formik'
import { cn } from '@/lib/utils'
import { useTranslation } from '@/i18n'
import { ChevronDown, Search } from 'lucide-react'
import { Portal } from '@headlessui/react'
import { Input } from './input'
import { OptionsScrollArea } from './options-scroll-area'
import { MultiSelectField } from './select-controls'
import { useAppSelector } from '@/store/hooks'
import { useDropdownPosition } from '@/hooks'

/** Single label/value option used by the multi-select components. */
interface Option {
  label: string
  value: string
  disabled?: boolean
}

/** Props for the Formik-aware FormMultiSelect, a multi-select combobox bound to an array form field by name with optional search, icon, and size variants. */
interface FormMultiSelectProps {
  label?: string
  name: string
  id?: string
  options: Option[]
  showValidation?: boolean
  className?: string
  icon?: React.ReactNode
  placeholder?: string
  searchable?: boolean
  maxVisibleItems?: number
  disabled?: boolean
  size?: 'default' | 'sm' | 'lg'
  required?: boolean
}

/**
 * FormMultiSelect is a client component that uses Formik's useField/useFormikContext to bind a multi-value, badge-rendered combobox to a form field, showing validation errors after the field is dirty or the form has been submitted.
 */
export const FormMultiSelect = ({
  label,
  name,
  id,
  options,
  showValidation = true,
  className,
  icon,
  placeholder: placeholderProp,
  searchable = true,
  maxVisibleItems = 5,
  disabled = false,
  size = 'default',
  required = false,
}: FormMultiSelectProps) => {
  const { t } = useTranslation()
  const placeholder = placeholderProp ?? (t('common.selectPlaceholder') || 'Select…')
  const [field, meta, helpers] = useField(name)
  const { submitCount } = useFormikContext()
  const isDirty = Array.isArray(meta.initialValue) && Array.isArray(meta.value) ? JSON.stringify(meta.initialValue) !== JSON.stringify(meta.value) : meta.initialValue !== meta.value
  const hasError = (isDirty || submitCount > 0) && meta.error
  const [open, setOpen] = useState(false)
  const [search, setSearch] = useState('')
  const containerRef = useRef<HTMLDivElement>(null)
  const triggerRef = useRef<HTMLDivElement>(null)
  const buttonRef = useRef<HTMLButtonElement>(null)
  const dropdownRef = useRef<HTMLDivElement>(null)
  const isRTL = useAppSelector((s) => s.theme.rtlClass) === 'rtl'
  const generatedId = useId()
  const controlId = id ?? generatedId

  // Filtered options
  const filteredOptions = useMemo(() => {
    if (!searchable || !search) return options
    return options.filter((opt) => opt.label.toLowerCase().includes(search.toLowerCase()))
  }, [search, options, searchable])

  // Handle outside click
  useEffect(() => {
    if (!open) return
    const handleClick = (e: MouseEvent) => {
      // The panel is portalled out of the field, so it has to be asked as well before a click counts as "outside".
      if (!containerRef.current?.contains(e.target as Node) && !dropdownRef.current?.contains(e.target as Node)) {
        setOpen(false)
      }
    }
    document.addEventListener('mousedown', handleClick)
    return () => document.removeEventListener('mousedown', handleClick)
  }, [open])

  // The panel is drawn in a portal at viewport coordinates, so the height it would like is decided here and the
  // height it actually gets comes back from the positioning hook, capped to the room on the side it opened into.
  const preferredMaxHeight = maxVisibleItems * 40 + 8 + (searchable ? 50 : 0)
  const position = useDropdownPosition(triggerRef, open, preferredMaxHeight)
  const panelMaxHeight = position?.maxHeight ?? preferredMaxHeight
  const listMaxHeight = Math.max(panelMaxHeight - (searchable ? 50 : 0) - 8, 40)

  // Value helpers
  const isSelected = (val: string) => (Array.isArray(field.value) ? field.value.includes(val) : false)

  const handleSelect = (val: string) => {
    let newValue = Array.isArray(field.value) ? [...field.value] : []
    if (newValue.includes(val)) {
      newValue = newValue.filter((v) => v !== val)
    } else {
      newValue.push(val)
    }
    helpers.setValue(newValue).finally(() => helpers.setTouched(true))
    // With a single option there is nothing else to pick, so the panel closes instead of waiting for an outside click.
    if (options.length === 1) setOpen(false)
  }

  const handleClear = () => {
    helpers.setValue([])
    setSearch('')
  }

  const selectedOptions = options.filter((opt) => isSelected(opt.value))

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
          hasValue={Array.isArray(field.value) && field.value.length > 0}
          placeholder={placeholder}
          icon={icon}
          chevron={<ChevronDown className={cn('h-4 w-4 transition-transform', open && 'rotate-180')} />}
          disabled={disabled}
          size={size}
          buttonRef={buttonRef}
          onToggle={() => setOpen((v) => !v)}
          onRemove={(opt) => handleSelect(opt.value)}
          onClear={handleClear}
        />
        {/* Rendered through a portal so a container that clips its overflow - a modal panel, a card, a scrolling table -
            cannot cut the panel off; inside a headless-ui Dialog the portal is registered as part of the dialog, so
            clicking the panel neither closes the modal nor fights its focus trap. */}
        {open && (
          <Portal>
            <div
              ref={dropdownRef}
              className={cn('fixed z-999 overflow-hidden rounded-lg border border-border bg-surface text-foreground shadow-lg', 'custom-select')}
              style={{
                top: position?.bottom === undefined ? `${position?.top ?? 0}px` : undefined,
                bottom: position?.bottom === undefined ? undefined : `${position.bottom}px`,
                left: `${position?.left ?? 0}px`,
                width: `${position?.width ?? 0}px`,
                maxHeight: `${panelMaxHeight}px`,
                zIndex: position?.zIndex,
              }}
            >
              {searchable && (
                <div className="sticky top-0 z-10 flex items-center border-b border-border bg-surface p-1.5" onClick={(e) => e.stopPropagation()}>
                  <Input
                    name={name}
                    id={`${controlId}-search`}
                    type="text"
                    icon={<Search className="pointer-events-none h-4 w-4 text-subtle-foreground" />}
                    placeholder={t('common.search') || 'Search...'}
                    value={search}
                    onChange={(e) => setSearch(e.target.value)}
                    autoFocus
                    showError={false}
                  />
                </div>
              )}
              <OptionsScrollArea maxHeight={listMaxHeight} isRTL={isRTL}>
                <ul>
                  {filteredOptions.length === 0 && <li className="px-3 py-6 text-center text-sm text-subtle-foreground">{t('common.noOptions') || 'No options'}</li>}
                  {filteredOptions.map((opt) => (
                    <li
                      key={opt.value}
                      className={cn(
                        'mx-1 my-0.5 flex cursor-pointer items-center gap-2 rounded-md px-3 py-1.5 hover:bg-surface-2',
                        isSelected(opt.value) && 'bg-primary/10 text-primary',
                        opt.disabled && 'pointer-events-none opacity-50',
                      )}
                      onClick={() => handleSelect(opt.value)}
                    >
                      {isSelected(opt.value) && <input type="checkbox" checked={isSelected(opt.value)} readOnly className="form-checkbox h-4 w-4 text-primary" />}
                      <span>{opt.label}</span>
                    </li>
                  ))}
                </ul>
              </OptionsScrollArea>
            </div>
          </Portal>
        )}
      </div>
      {showValidation && (isDirty || submitCount > 0) && hasError && <div className="mt-1.5 text-xs font-medium text-danger">{meta.error}</div>}
    </div>
  )
}
