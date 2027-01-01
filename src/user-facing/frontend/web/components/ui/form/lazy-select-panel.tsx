'use client'

import { useEffect, useRef, type RefObject } from 'react'
import { Portal } from '@headlessui/react'
import { Search } from 'lucide-react'
import { useTranslation } from '@/i18n'
import { cn } from '@/lib/utils'
import { useDropdownPosition } from '@/hooks'
import { useAppSelector } from '@/store/hooks'
import { Input } from './input'
import { LazyOptionList, type LazyOptionListProps } from './lazy-option-list'
import { OptionsScrollArea } from './options-scroll-area'
import type { useOptionLoader } from './use-option-loader'

/** The heights, in pixels, that the panel needs besides its list. */
const SEARCH_BOX_HEIGHT = 50
const PANEL_PADDING = 8

/** Props for LazySelectPanel: the option loader it shows, what is selected, and the place of the panel. */
interface LazySelectPanelProps extends Pick<LazyOptionListProps, 'multiple' | 'isSelected' | 'onSelect'> {
  /** What `useOptionLoader` returned to the field. */
  loader: ReturnType<typeof useOptionLoader>
  /** The field's name and control id, from which the search box takes its own. */
  name: string
  controlId: string
  open: boolean
  /** Called on a press outside both the field and the panel. */
  onClose: () => void
  /** The whole field, a press in which is not "outside". */
  containerRef: RefObject<HTMLElement | null>
  /** The part of the field the panel is drawn against. */
  anchorRef: RefObject<HTMLElement | null>
  searchable: boolean
  maxVisibleItems: number
}

/** The dropdown panel of a lazy select: the search box over a scrolling list that asks for its next page at the end. */
export const LazySelectPanel = ({
  loader,
  name,
  controlId,
  open,
  onClose,
  containerRef,
  anchorRef,
  searchable,
  maxVisibleItems,
  ...selection
}: LazySelectPanelProps) => {
  const { t } = useTranslation()
  const panelRef = useRef<HTMLDivElement>(null)
  const isRTL = useAppSelector((s) => s.theme.rtlClass) === 'rtl'

  useEffect(() => {
    if (!open) return
    const handleClick = (e: MouseEvent) => {
      // The panel is portalled out of the field, so it has to be asked as well before a click counts as "outside".
      if (!containerRef.current?.contains(e.target as Node) && !panelRef.current?.contains(e.target as Node)) onClose()
    }
    document.addEventListener('mousedown', handleClick)
    return () => document.removeEventListener('mousedown', handleClick)
  }, [open, onClose, containerRef])

  const handleScroll = ({ scrollTop, scrollHeight, clientHeight }: HTMLElement) => {
    if (scrollHeight - scrollTop <= clientHeight + 20) loader.loadMore()
  }

  const handleRetry = () => {
    // The Retry button goes away with the error, so the focus moves to the panel first rather than being lost.
    panelRef.current?.focus({ preventScroll: true })
    loader.retry()
  }

  // The panel is drawn in a portal at viewport coordinates, so the height it would like is decided here and the
  // height it actually gets comes back from the positioning hook, capped to the room on the side it opened into.
  const heightBesidesList = (searchable ? SEARCH_BOX_HEIGHT : 0) + PANEL_PADDING
  const preferredMaxHeight = maxVisibleItems * 40 + heightBesidesList
  const position = useDropdownPosition(anchorRef, open, preferredMaxHeight)
  const panelMaxHeight = position?.maxHeight ?? preferredMaxHeight
  const listMaxHeight = Math.max(panelMaxHeight - heightBesidesList, 40)

  // Rendered through a portal so a container that clips its overflow - a modal panel, a card, a scrolling table -
  // cannot cut the panel off; inside a headless-ui Dialog the portal is registered as part of the dialog, so
  // clicking the panel neither closes the modal nor fights its focus trap.
  return (
    <Portal>
      <div
        ref={panelRef}
        tabIndex={-1}
        className={cn(
          'fixed z-999 overflow-hidden rounded-lg border border-border bg-surface text-foreground shadow-lg outline-hidden',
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
              value={loader.search}
              onChange={(e) => loader.setSearch(e.target.value)}
              autoFocus
              showError={false}
            />
          </div>
        )}
        <OptionsScrollArea maxHeight={listMaxHeight} isRTL={isRTL} onScrollY={handleScroll}>
          <LazyOptionList {...selection} options={loader.options} loading={loader.loading} error={loader.error} onRetry={handleRetry} />
        </OptionsScrollArea>
      </div>
    </Portal>
  )
}
