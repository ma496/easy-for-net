import type { ReactNode, Ref } from 'react'
import type { LucideIcon } from 'lucide-react'
import { cn } from '@/lib/utils'

/** Props for the {@link StatusBody} component. */
export interface StatusBodyProps {
  /** The HTTP-style status shown as a badge above the title, e.g. 404; no badge when omitted. */
  code?: number
  icon: LucideIcon
  /** The icon's colour: `danger` (the default) for an error, `primary` for a screen that offers a choice. */
  tone?: 'danger' | 'primary'
  title: string
  message: ReactNode
  /** What the visitor can do next, under the message. */
  action?: ReactNode
  /** Makes the title focusable from script, for a screen that appears in place of another. */
  titleRef?: Ref<HTMLHeadingElement>
  /** The message's id; with `titleRef`, the title is read together with it. */
  messageId?: string
  /** Fades the column in; off where the frame around it already does. */
  animate?: boolean
}

/**
 * The centred column of a status view: an icon tile, the status code, a title and message, and an action.
 * It is no landmark and paints no background, so it fits inside a shell's `<main>` as well as in {@link StatusScreen}.
 * It holds no hooks, so a server component may render it and pass `icon` as a component.
 */
export const StatusBody = ({ code, icon: Icon, tone = 'danger', title, message, action, titleRef, messageId, animate = true }: StatusBodyProps) => {
  const focusProps = titleRef ? { ref: titleRef, tabIndex: -1, 'aria-describedby': messageId } : {}

  return (
    <div className={cn('w-full max-w-md', animate && 'animate-fade-up', 'text-center')}>
      <div className="mx-auto mb-6 flex size-16 items-center justify-center rounded-2xl border border-border bg-surface shadow-xs">
        <Icon className={tone === 'primary' ? 'size-8 text-primary' : 'size-8 text-danger'} strokeWidth={1.6} />
      </div>
      {code !== undefined && <span className="badge badge-danger mb-3 tabular-nums">{code}</span>}
      <h1 {...focusProps} className={cn('text-2xl font-semibold tracking-tight wrap-break-word sm:text-3xl', titleRef && 'outline-none')}>
        {title}
      </h1>
      <p id={messageId} className="mt-3 text-sm leading-relaxed wrap-break-word text-muted-foreground sm:text-base">
        {message}
      </p>
      {action}
    </div>
  )
}
