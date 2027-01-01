import type { ListRequestDto } from '@/store/api'
import type { UseOptionLoaderOptions } from './use-option-loader'

/** The props both lazy select fields take: how to load their options, and how the field looks and behaves. */
export interface LazyFieldProps<TItem, TRequest extends ListRequestDto<string>> extends Omit<UseOptionLoaderOptions<TItem, TRequest>, 'selectedIds'> {
  label?: string
  name: string
  id?: string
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
