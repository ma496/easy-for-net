'use client'

import { useState, useMemo, useRef, useEffect, useCallback, useId } from 'react'
import { useField, useFormikContext } from 'formik'
import { cn } from '@/lib/utils'
import { useTranslation } from '@/i18n'
import { ChevronDown, Search } from 'lucide-react'
import { TypedUseLazyQuery } from '@reduxjs/toolkit/query/react'
import { ListDto } from '@/store/api'
import { Loader } from '..'
import { useDebounce, useDropdownPosition } from '@/hooks'
import { Input } from './input'
import { OptionsScrollArea } from './options-scroll-area'
import { SelectClearButton, ignoreHeldEnter } from './select-controls'
import { Portal } from '@headlessui/react'
import { useAppSelector } from '@/store/hooks'

/** Single label/value option used by the lazy-loaded select components. */
interface Option {
  label: string
  value: string
  disabled?: boolean
}

/** Props for the Formik-aware FormLazySelect, a single-select that fetches pages of options on demand via a RTK Query lazy hook and binds the selected value to a form field. */
interface FormLazySelectProps<TItem, TRequest> {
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
  generateRequest?: (search: string, page: number, pageSize: number) => TRequest
  required?: boolean
}

/**
 * FormLazySelect is a client component that combines a Formik-bound string field with debounced, server-paginated option fetching, infinite scroll, and the ability to fetch the label of a pre-selected item that is not in the current page.
 */
export const FormLazySelect = <TItem, TRequest>({
  label,
  name,
  id,
  useLazyQuery,
  getLabel,
  getValue,
  isDisabled = () => false,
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
  generateRequest,
  required = false,
}: FormLazySelectProps<TItem, TRequest>) => {
  const { t } = useTranslation()
  const placeholder = placeholderProp ?? (t('common.selectPlaceholder') || 'Select…')
  const [field, meta, helpers] = useField(name)
  const { submitCount } = useFormikContext()
  const isDirty = meta.initialValue !== meta.value
  const hasError = (isDirty || submitCount > 0) && meta.error
  const [open, setOpen] = useState(false)
  const [search, setSearch] = useState('')
  const debouncedSearch = useDebounce(search, 500)
  const [page, setPage] = useState(1)
  const [hasMore, setHasMore] = useState(true)
  const [fetchedOptions, setFetchedOptions] = useState<Option[]>([])
  const [isLoadingMore, setIsLoadingMore] = useState(false)
  const containerRef = useRef<HTMLDivElement>(null)
  const triggerRef = useRef<HTMLDivElement>(null)
  const buttonRef = useRef<HTMLButtonElement>(null)
  const dropdownRef = useRef<HTMLDivElement>(null)
  const isRTL = useAppSelector((s) => s.theme.rtlClass) === 'rtl'
  const generatedId = useId()
  const controlId = id ?? generatedId
  const [trigger, { data, isFetching }] = useLazyQuery()
  const [triggerSelected, { data: selectedData }] = useLazyQuery()

  const [storedOptions, setStoredOptions] = useState<Option[]>([])

  const getLabelRef = useRef(getLabel)
  const getValueRef = useRef(getValue)
  const isDisabledRef = useRef(isDisabled)
  const generateRequestRef = useRef(generateRequest)

  useEffect(() => {
    getLabelRef.current = getLabel
    getValueRef.current = getValue
    isDisabledRef.current = isDisabled
    generateRequestRef.current = generateRequest
  }, [getLabel, getValue, isDisabled, generateRequest])

  const allOptions = useMemo(() => {
    const optionsMap = new Map<string, Option>()
    storedOptions.forEach((opt) => optionsMap.set(opt.value, opt))
    fetchedOptions.forEach((opt) => optionsMap.set(opt.value, opt))
    return Array.from(optionsMap.values())
  }, [storedOptions, fetchedOptions])

  useEffect(() => {
    if (selectedItemId && !allOptions.some(opt => opt.value === selectedItemId)) {
      let request: TRequest

      if (generateRequestRef.current) {
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        request = generateRequestRef.current('', 1, pageSize) as any
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        (request as any).includeIds = [selectedItemId]
      } else {
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        const internalRequest: any = {
          page: 1,
          pageSize: 1,
          includeIds: [selectedItemId],
        }
        request = internalRequest as TRequest
      }
      triggerSelected(request)
    }
  }, [selectedItemId, triggerSelected, pageSize, allOptions])

  useEffect(() => {
    if (selectedData?.items && selectedItemId) {
      const selectedItemDetail = selectedData.items.find((item) => getValueRef.current(item) === selectedItemId)
      if (selectedItemDetail) {
        setStoredOptions((prev) => {
          if (prev.some((opt) => opt.value === selectedItemId)) return prev
          return [
            ...prev,
            {
              label: getLabelRef.current(selectedItemDetail),
              value: getValueRef.current(selectedItemDetail),
              disabled: isDisabledRef.current(selectedItemDetail),
            },
          ]
        })
      }
    }
  }, [selectedData, selectedItemId])

  // A new search starts the list over from its first page.
  const [searchedFor, setSearchedFor] = useState(debouncedSearch)
  if (debouncedSearch !== searchedFor) {
    setSearchedFor(debouncedSearch)
    setPage(1)
    setHasMore(true)
    setFetchedOptions([])
  }

  useEffect(() => {
    if (hasMore) {
      let request: TRequest

      if (generateRequestRef.current) {
        request = generateRequestRef.current(debouncedSearch, page, pageSize)
      } else {
        // eslint-disable-next-line @typescript-eslint/no-explicit-any
        const internalRequest: any = {
          page,
          pageSize,
        }
        const trimmedSearch = debouncedSearch.trim()
        if (trimmedSearch) {
          internalRequest.search = trimmedSearch
        }
        request = internalRequest as TRequest
      }
      trigger(request)
    }
  }, [debouncedSearch, page, hasMore, pageSize, trigger])

  useEffect(() => {
    if (data?.items) {
      const newOptions = data.items.map((item) => ({
        label: getLabelRef.current(item),
        value: getValueRef.current(item),
        disabled: isDisabledRef.current(item),
      }))

      if (page === 1) {
        setFetchedOptions(newOptions)
      } else {
        setFetchedOptions((prev) => {
          const existingValues = new Set(prev.map((o) => o.value))
          const filteredNewOptions = newOptions.filter((o) => !existingValues.has(o.value))
          return [...prev, ...filteredNewOptions]
        })
      }

      if (data.items.length < pageSize) {
        setHasMore(false)
      }
    }
  }, [data, page, pageSize])

  // A page asked for by scrolling has arrived once a fetch finishes.
  const [wasFetching, setWasFetching] = useState(isFetching)
  if (isFetching !== wasFetching) {
    setWasFetching(isFetching)
    if (!isFetching) {
      setIsLoadingMore(false)
    }
  }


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

  const handleScroll = useCallback(
    (element: HTMLElement) => {
      if (element) {
        const { scrollTop, scrollHeight, clientHeight } = element
        if (scrollHeight - scrollTop <= clientHeight + 20 && hasMore && !isFetching && !isLoadingMore) {
          setIsLoadingMore(true)
          setPage((prevPage) => prevPage + 1)
        }
      }
    },
    [hasMore, isFetching, isLoadingMore],
  )

  const isSelected = (val: string) => field.value === val

  const handleSelect = useCallback(
    (opt: Option) => {
      if (field.value === opt.value) {
        setOpen(false)
        return;
      }

      if (!storedOptions.some((o) => o.value === opt.value)) {
        setStoredOptions((prev) => [...prev, opt])
      }
      helpers.setValue(opt.value).finally(() => helpers.setTouched(true))
      setOpen(false)
    },
    [field.value, helpers, storedOptions],
  )

  const handleClear = useCallback(() => {
    // Back to the empty value the form started with, if it started empty: another one would count as a change
    // and show a required field's error at once.
    helpers.setValue(meta.initialValue ? undefined : meta.initialValue)
    setSearch('')
  }, [helpers, meta.initialValue])

  // The panel is drawn in a portal at viewport coordinates, so the height it would like is decided here and the
  // height it actually gets comes back from the positioning hook, capped to the room on the side it opened into.
  const preferredMaxHeight = maxVisibleItems * 40 + 8 + (searchable ? 50 : 0)
  const position = useDropdownPosition(triggerRef, open, preferredMaxHeight)
  const panelMaxHeight = position?.maxHeight ?? preferredMaxHeight
  const listMaxHeight = Math.max(panelMaxHeight - (searchable ? 50 : 0) - 8, 40)

  const selectedOption = allOptions.find((opt) => opt.value === field.value)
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
            {selectedOption ? selectedOption.label : placeholder}
          </span>
          <span className="pointer-events-none absolute inset-e-3 top-1/2 -translate-y-1/2">
            <ChevronDown className={cn('h-4 w-4 transition-transform', open && 'rotate-180')} />
          </span>
        </button>
        {showClear && <SelectClearButton name={label || selectedOption?.label} disabled={disabled} onClear={handleClear} buttonRef={buttonRef} />}
        {/* Rendered through a portal so a container that clips its overflow - a modal panel, a card, a scrolling table -
            cannot cut the panel off; inside a headless-ui Dialog the portal is registered as part of the dialog, so
            clicking the panel neither closes the modal nor fights its focus trap. */}
        <Portal>
          <div
            ref={dropdownRef}
            className={cn(
              'fixed z-999 overflow-hidden rounded-lg border border-border bg-surface text-foreground shadow-lg',
              'custom-select',
              !open && 'hidden',
            )}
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
                  name={`${name}-search`}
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
            <OptionsScrollArea maxHeight={listMaxHeight} isRTL={isRTL} onScrollY={handleScroll}>
              <ul className="overflow-hidden">
                {isFetching && page === 1 && (
                  <li className="flex items-center justify-center px-3 py-3 text-subtle-foreground">
                    <Loader />
                  </li>
                )}
                {!isFetching && fetchedOptions.length === 0 && <li className="px-3 py-6 text-center text-sm text-subtle-foreground">{t('common.noOptions') || 'No options'}</li>}
                {fetchedOptions.map((opt) => (
                  <li
                    key={opt.value}
                    className={cn(
                      'mx-1 my-0.5 flex cursor-pointer items-center gap-2 rounded-md px-3 py-1.5 hover:bg-surface-2',
                      isSelected(opt.value) && 'bg-primary/10 text-primary',
                      opt.disabled && 'pointer-events-none opacity-50',
                    )}
                    onClick={() => handleSelect(opt)}
                  >
                    <span className="truncate">{opt.label}</span>
                    {isSelected(opt.value) && <span className="ml-auto">Selected</span>} {/* Optional indicator */}
                  </li>
                ))}
                {isFetching && page > 1 && (
                  <li className="flex items-center justify-center px-3 py-3 text-subtle-foreground">
                    <Loader />
                  </li>
                )}
              </ul>
            </OptionsScrollArea>
          </div>
        </Portal>
      </div>
      {showValidation && (isDirty || submitCount > 0) && hasError && <div className="mt-1.5 text-xs font-medium text-danger">{meta.error}</div>}
    </div>
  )
}
