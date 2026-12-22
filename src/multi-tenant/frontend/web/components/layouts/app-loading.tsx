import React from 'react'
import { cva, type VariantProps } from 'class-variance-authority'
import { Loader } from '@/components/ui'
import { cn } from '@/lib/utils'

/**
 * How much room the loader takes: `screen` fills the window and paints the background (the app
 * bootstrapping, the account flows); `content` sits in the app shell's content column, under its
 * header and inside its padding, so it neither paints over the shell nor grows the page past the window.
 */
export const appLoadingVariants = cva('flex items-center justify-center', {
  variants: {
    fill: {
      screen: 'h-screen bg-background',
      content: 'min-h-[50vh]',
    },
  },
  defaultVariants: { fill: 'screen' },
})

/** Props for {@link AppLoading}. */
export interface AppLoadingProps extends React.HTMLAttributes<HTMLDivElement>, VariantProps<typeof appLoadingVariants> {}

/**
 * AppLoading is a centered loading spinner: full-screen while the application is bootstrapping, or
 * sized to the shell's content area (`fill="content"`) while a screen inside it loads.
 */
export const AppLoading = React.forwardRef<HTMLDivElement, AppLoadingProps>(({ fill, className, ...props }, ref) => (
  <div ref={ref} className={cn(appLoadingVariants({ fill }), className)} {...props}>
    <Loader size="lg" />
  </div>
))
AppLoading.displayName = 'AppLoading'
