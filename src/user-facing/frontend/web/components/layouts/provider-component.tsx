'use client'
import App from '@/App'
import { store } from '@/store'
import { Provider } from 'react-redux'
import { ReactNode } from 'react'
import { NuqsAdapter } from 'nuqs/adapters/next/app'
import { BarProgressProvider } from './bar-progress-provider'

/**
 * Props for the {@link ProviderComponent}, accepting the children to wrap with the global providers.
 */
interface IProps {
  children?: ReactNode
}

/**
 * Top-level provider tree that composes the Redux store, Nuqs URL-state adapter and the bar-progress provider around the root {@link App} component.
 * Nothing here holds rendering back: the guarded areas wait on the account info inside their own `AuthGuard`.
 *
 * It holds no Suspense boundary: one above the page would start the response streaming before the page
 * renders, so a `notFound()` (the `[...missing]` catch-all's, or any page's) could no longer answer 404
 * and would ship as a 200 with `noindex` - a soft 404. Every page renders per request, so nothing here
 * needs one; a segment that wants a loading state uses its own `loading.tsx` below the root.
 */
export const ProviderComponent = ({ children }: IProps) => {
  return (
    <Provider store={store}>
      <NuqsAdapter>
        <BarProgressProvider>
          <App>{children}</App>
        </BarProgressProvider>
      </NuqsAdapter>
    </Provider>
  )
}

