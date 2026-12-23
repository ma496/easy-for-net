'use client'

import { X } from 'lucide-react'
import { useTranslation } from '@/i18n'
import { cn } from '@/lib/utils'

/**
 * Key handler for a select's own buttons: drops the Enter key's auto-repeat. Clearing a field or removing a chip moves
 * focus to another button, and a key still held down would press that one too - opening the menu, or removing chip after chip.
 */
export const ignoreHeldEnter = (e: React.KeyboardEvent) => {
  if (e.repeat && e.key === 'Enter') e.preventDefault()
}

/** Props for SelectClearButton. */
interface SelectClearButtonProps {
  /** What is cleared: the field's label, else the selected option's; without either the button says "Clear selection". */
  name?: string
  disabled?: boolean
  onClear: () => void
  /** The select's trigger, which takes the focus once this button has nothing left to clear. */
  buttonRef: React.RefObject<HTMLButtonElement | null>
}

/**
 * The X that empties a select. It sits beside the trigger, over its end padding, never inside it: a button cannot hold another button.
 */
export const SelectClearButton = ({ name, disabled, onClear, buttonRef }: SelectClearButtonProps) => {
  const { t } = useTranslation()

  return (
    <button
      type="button"
      disabled={disabled}
      aria-label={name ? t('common.clearField', { name }) || `Clear ${name}` : t('table.selection.clear') || 'Clear selection'}
      className="absolute inset-e-7 top-1/2 grid size-6 -translate-y-1/2 cursor-pointer place-content-center rounded-sm text-subtle-foreground hover:text-muted-foreground focus-visible:ring-2 focus-visible:ring-primary focus-visible:outline-hidden disabled:pointer-events-none"
      onKeyDown={ignoreHeldEnter}
      onClick={() => {
        onClear()
        buttonRef.current?.focus({ preventScroll: true })
      }}
    >
      <X size={16} />
    </button>
  )
}

/** Props for SelectChips. */
interface SelectChipsProps<TOption extends { label: string; value: string }> {
  options: TOption[]
  disabled?: boolean
  onRemove: (option: TOption) => void
  /** The select's trigger, which takes the focus once the last chip is gone. */
  buttonRef: React.RefObject<HTMLButtonElement | null>
}

/**
 * The selected options of a multi-select as chips, each with a button that removes it. Only those buttons take the pointer;
 * a click anywhere else on a chip falls through to the trigger stretched behind the chips.
 */
export const SelectChips = <TOption extends { label: string; value: string }>({ options, disabled, onRemove, buttonRef }: SelectChipsProps<TOption>) => {
  const { t } = useTranslation()

  const handleRemove = (e: React.MouseEvent<HTMLButtonElement>, option: TOption) => {
    // The focus moves before the chip goes: to the next chip, else the previous one, else the trigger.
    const chip = e.currentTarget.closest('[data-chip]')
    const neighbour = chip?.nextElementSibling ?? chip?.previousElementSibling
    const target = neighbour?.querySelector('button') ?? buttonRef.current
    target?.focus({ preventScroll: true })
    onRemove(option)
  }

  return (
    <div className="flex max-w-full min-w-0 flex-wrap items-center gap-1">
      {options.map((opt) => (
        <span key={opt.value} data-chip className="badge max-w-full min-w-0 badge-outline-secondary pe-1">
          <span className="truncate">{opt.label}</span>
          {/* A 24px target: the negative margins keep the chip as small as its 12px glyph needs. */}
          <button
            type="button"
            disabled={disabled}
            aria-label={t('common.removeItem', { name: opt.label }) || `Remove ${opt.label}`}
            className="pointer-events-auto -my-0.5 -ms-0.5 -me-1.5 grid size-6 shrink-0 cursor-pointer place-content-center rounded-full text-primary hover:text-danger focus-visible:ring-2 focus-visible:ring-primary focus-visible:outline-hidden disabled:pointer-events-none"
            onKeyDown={ignoreHeldEnter}
            onClick={(e) => handleRemove(e, opt)}
          >
            <X size={12} />
          </button>
        </span>
      ))}
    </div>
  )
}

/** Props for MultiSelectField. */
interface MultiSelectFieldProps<TOption extends { label: string; value: string }> {
  id: string
  /** The field's own label, which names the clear button. */
  label?: string
  /** The selected options that can be shown, in the order they are shown. */
  selected: TOption[]
  /** Whether the field holds any value, one whose option has not loaded yet included. */
  hasValue: boolean
  placeholder: string
  icon?: React.ReactNode
  /** The arrow at the end of the field. */
  chevron: React.ReactNode
  disabled?: boolean
  size?: 'default' | 'sm' | 'lg'
  /** Keeps the placeholder on one line and dims the icon and arrow while nothing is selected. */
  quietWhenEmpty?: boolean
  buttonRef: React.RefObject<HTMLButtonElement | null>
  onToggle: () => void
  onRemove: (option: TOption) => void
  onClear: () => void
}

/**
 * The closed face of a multi-select, rendered inside the select's `relative` wrapper. The trigger is a button stretched
 * behind the content, so it draws the field (border, focus ring, error and disabled looks) while the chips' own buttons stay
 * beside it; the content is what gives the field its height and lets every click but a chip button's through to the trigger.
 */
export const MultiSelectField = <TOption extends { label: string; value: string }>({
  id,
  label,
  selected,
  hasValue,
  placeholder,
  icon,
  chevron,
  disabled = false,
  size = 'default',
  quietWhenEmpty = false,
  buttonRef,
  onToggle,
  onRemove,
  onClear,
}: MultiSelectFieldProps<TOption>) => {
  const tone = quietWhenEmpty && !hasValue ? 'text-subtle-foreground' : disabled ? 'text-muted-foreground' : 'text-foreground'

  return (
    <>
      <button
        ref={buttonRef}
        type="button"
        id={id}
        disabled={disabled}
        className="form-input absolute inset-0 h-full cursor-pointer bg-transparent"
        style={{ backgroundImage: 'none' }}
        onKeyDown={ignoreHeldEnter}
        onClick={onToggle}
      >
        <span className="sr-only">{selected.map((opt) => opt.label).join(', ') || placeholder}</span>
      </button>
      {icon && <span className={cn('pointer-events-none absolute inset-s-3 top-1/2 -translate-y-1/2', tone)}>{icon}</span>}
      <div
        className={cn(
          'pointer-events-none relative flex min-h-9 w-full flex-wrap items-center gap-1 border border-transparent px-3 py-0.5 pe-10 text-start text-sm',
          tone,
          icon && 'ps-10',
          hasValue && 'pe-14',
          size === 'sm' && 'min-h-8 text-[13px] leading-[calc(1.25/0.875)]',
          size === 'lg' && 'py-1.75 text-base',
        )}
      >
        {hasValue ? (
          <SelectChips options={selected} disabled={disabled} onRemove={onRemove} buttonRef={buttonRef} />
        ) : (
          // The trigger already says the placeholder.
          <span aria-hidden="true" className={cn('min-w-0 flex-1 text-subtle-foreground', quietWhenEmpty && 'truncate')}>
            {placeholder}
          </span>
        )}
      </div>
      {hasValue && <SelectClearButton name={label} disabled={disabled} onClear={onClear} buttonRef={buttonRef} />}
      <span className={cn('pointer-events-none absolute inset-e-3 top-1/2 -translate-y-1/2', tone)}>{chevron}</span>
    </>
  )
}
