'use client'

import type { Ref } from 'react'
import { Filter } from 'lucide-react'
import { useTranslation } from '@/i18n'
import { DataTableToolbarButton } from './toolbar-button'

/**
 * Props for the DataTableFilterButton, describing its open state, toggle handler, and the number of active filters to display in a badge.
 */
interface DataTableFilterButtonProps {
  isOpen: boolean
  onToggle: () => void
  activeFiltersCount?: number
  /** The button itself, for a screen that moves the focus back to it. */
  ref?: Ref<HTMLButtonElement>
}

/**
 * Icon-only toolbar button that opens or closes a table's filter panel, with its label in a tooltip and a badge counting the active filters.
 */
export const DataTableFilterButton = ({ isOpen, onToggle, activeFiltersCount = 0, ref }: DataTableFilterButtonProps) => {
  const { t } = useTranslation()

  return (
    <DataTableToolbarButton ref={ref} label={t('table.filter.button') || 'Filters'} icon={<Filter size={16} />} active={isOpen} aria-expanded={isOpen} onClick={onToggle}>
    {activeFiltersCount > 0 && (
      <span className="absolute -top-1.5 -end-1.5 flex h-4.5 min-w-4.5 items-center justify-center rounded-full bg-primary px-1 text-[10px] font-semibold text-primary-foreground ring-2 ring-surface">
        {activeFiltersCount}
      </span>
    )}
    </DataTableToolbarButton>
  )
}
