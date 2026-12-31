'use client'

import type { ApiError } from '@/lib/utils'
import { ApiErrorMessages } from '../api-error-messages'

/** Props for the ListError. */
interface ListErrorProps {
  error: ApiError
}

/** Why a list failed to load, shown in place of its table. */
export const ListError = ({ error }: ListErrorProps) => (
  <div className="py-6">
    <ApiErrorMessages error={error} />
  </div>
)
