'use client'

import React, { useState, useRef, useEffect, useCallback } from 'react'
import { createPortal } from 'react-dom'
import { cn } from '@/lib/utils'
import { Transition } from '@headlessui/react'

/** Allowed placements for the Tooltip relative to its trigger element. */
type TooltipPosition = 'top' | 'bottom' | 'left' | 'right'

/** Props for the Tooltip component, which wraps any element and shows a portal-rendered floating label on hover, or by touch. */
interface TooltipProps {
  content: React.ReactNode
  children: React.ReactNode
  position?: TooltipPosition
  className?: string
  delay?: number
  animate?: boolean
}

/** Computed absolute coordinates (accounting for scroll) and chosen placement for a Tooltip. */
interface TooltipCoords {
  top: number
  left: number
  position: TooltipPosition
  /** Where the arrow of a top or bottom tooltip sits, from the tooltip's left edge, so it points at the trigger. */
  arrowLeft?: number
}

/** The least space kept between a top or bottom tooltip and the sides of the screen. */
const VIEWPORT_MARGIN = 8

/** How long a finger rests on a control before its tooltip opens, in milliseconds. */
const HOLD_DELAY = 500

/** Whether a tap there already does something, so it cannot also be what opens the tooltip. */
const hasTapAction = (target: EventTarget) => target instanceof Element && target.closest('a[href], button:enabled, input:enabled, select:enabled, textarea:enabled') !== null

/**
 * Tooltip is a client component that displays a floating label with a directional arrow on hover, positioning itself with createPortal and recalculating on scroll and resize.
 * It supports a configurable delay, an optional transition animation, and a placement prop (top/bottom/left/right).
 * On a touch screen a tap opens it on anything a tap does nothing to (cut-off text, a disabled control), and holding a finger down opens it on a working control, which is then not pressed.
 * A top or bottom tooltip near the side of the screen is moved inside it, its arrow still pointing at the trigger.
 */
export const Tooltip = ({ content, children, position = 'top', className, delay = 200, animate = false }: TooltipProps) => {
  const [isVisible, setIsVisible] = useState(false)
  const [coords, setCoords] = useState<TooltipCoords | null>(null)
  const triggerRef = useRef<HTMLDivElement>(null)
  const tooltipRef = useRef<HTMLDivElement>(null)
  const timeoutRef = useRef<ReturnType<typeof setTimeout> | null>(null)
  /** Whether the touch in progress was held long enough to open the tooltip. */
  const heldRef = useRef(false)

  const calculatePosition = useCallback((triggerRect: DOMRect, tooltipRect: DOMRect, currentPosition: TooltipPosition): TooltipCoords => {
    let top = 0
    let left = 0

    switch (currentPosition) {
      case 'top':
        top = triggerRect.top - tooltipRect.height - 8
        left = triggerRect.left + (triggerRect.width - tooltipRect.width) / 2
        break
      case 'bottom':
        top = triggerRect.bottom + 8
        left = triggerRect.left + (triggerRect.width - tooltipRect.width) / 2
        break
      case 'left':
        top = triggerRect.top + (triggerRect.height - tooltipRect.height) / 2
        left = triggerRect.left - tooltipRect.width - 8
        break
      case 'right':
        top = triggerRect.top + (triggerRect.height - tooltipRect.height) / 2
        left = triggerRect.right + 8
        break
    }

    let arrowLeft: number | undefined
    if (currentPosition === 'top' || currentPosition === 'bottom') {
      const furthestLeft = document.documentElement.clientWidth - tooltipRect.width - VIEWPORT_MARGIN
      left = Math.max(VIEWPORT_MARGIN, Math.min(left, furthestLeft))
      arrowLeft = triggerRect.left + triggerRect.width / 2 - left
    }

    return { top: top + window.scrollY, left: left + window.scrollX, position: currentPosition, arrowLeft }
  }, [])

  const updatePosition = useCallback(() => {
    if (triggerRef.current && tooltipRef.current && isVisible) {
      const triggerRect = triggerRef.current.getBoundingClientRect()
      const tooltipRect = tooltipRef.current.getBoundingClientRect()

      if (tooltipRect.height === 0) return

      const newCoords = calculatePosition(triggerRect, tooltipRect, position)
      setCoords(newCoords)
    }
  }, [isVisible, position, calculatePosition])

  const setTooltipRef = useCallback((node: HTMLDivElement | null) => {
    tooltipRef.current = node
    if (node) {
      requestAnimationFrame(() => {
        updatePosition()
      })
    }
  }, [updatePosition])

  useEffect(() => {
    if (isVisible) {
      updatePosition()
      window.addEventListener('resize', updatePosition)
      window.addEventListener('scroll', updatePosition, true)
    }
    return () => {
      window.removeEventListener('resize', updatePosition)
      window.removeEventListener('scroll', updatePosition, true)
    }
  }, [isVisible, updatePosition])

  const cancelTimer = () => {
    if (timeoutRef.current) {
      clearTimeout(timeoutRef.current)
      timeoutRef.current = null
    }
  }

  const hide = useCallback(() => {
    if (timeoutRef.current) {
      clearTimeout(timeoutRef.current)
      timeoutRef.current = null
    }
    setIsVisible(false)
    setCoords(null)
  }, [])

  // A finger never "leaves", so a tooltip it opened closes at the next touch or click anywhere else.
  useEffect(() => {
    if (!isVisible) return
    const handlePointerDown = (event: PointerEvent) => {
      if (!triggerRef.current?.contains(event.target as Node)) hide()
    }
    document.addEventListener('pointerdown', handlePointerDown)
    return () => document.removeEventListener('pointerdown', handlePointerDown)
  }, [isVisible, hide])

  const handlePointerEnter = (event: React.PointerEvent) => {
    if (event.pointerType === 'touch') return
    timeoutRef.current = setTimeout(() => setIsVisible(true), delay)
  }

  const handlePointerLeave = (event: React.PointerEvent) => {
    if (event.pointerType !== 'touch') hide()
  }

  const handlePointerDown = (event: React.PointerEvent) => {
    heldRef.current = false
    if (event.pointerType !== 'touch' || !hasTapAction(event.target)) return
    // A second finger must not leave the first one's timer running.
    cancelTimer()
    timeoutRef.current = setTimeout(() => {
      heldRef.current = true
      setIsVisible(true)
    }, HOLD_DELAY)
  }

  const handlePointerUp = (event: React.PointerEvent) => {
    if (event.pointerType !== 'touch') return
    cancelTimer()
    if (heldRef.current) return
    if (isVisible || hasTapAction(event.target)) hide()
    else setIsVisible(true)
  }

  // The browser took the touch over (a scroll, a link's own menu), so no click follows it.
  const handlePointerCancel = () => {
    cancelTimer()
    heldRef.current = false
  }

  // Holding a control asked what it does, so letting go must not press it. A click with no detail came from the keyboard, not from that finger.
  const handleClickCapture = (event: React.MouseEvent) => {
    const wasHeld = heldRef.current
    heldRef.current = false
    if (!wasHeld || event.detail === 0) return
    event.preventDefault()
    event.stopPropagation()
  }

  return (
    <>
      <div
        ref={triggerRef}
        onPointerEnter={handlePointerEnter}
        onPointerLeave={handlePointerLeave}
        onPointerDown={handlePointerDown}
        onPointerUp={handlePointerUp}
        onPointerCancel={handlePointerCancel}
        onClickCapture={handleClickCapture}
        className="inline-block"
      >
        {children}
      </div>
      {typeof window !== 'undefined' &&
        createPortal(
          <Transition
            show={isVisible}
            as={React.Fragment}
            enter={animate ? "transition-all duration-200 ease-out" : ""}
            enterFrom={animate ? "opacity-0 scale-95" : ""}
            enterTo={animate ? "opacity-100 scale-100" : ""}
            leave={animate ? "transition-all duration-150 ease-in" : ""}
            leaveFrom={animate ? "opacity-100 scale-100" : ""}
            leaveTo={animate ? "opacity-0 scale-95" : ""}
          >
            <div
              ref={setTooltipRef}
              style={{
                top: coords?.top ?? 0,
                left: coords?.left ?? 0,
                visibility: coords ? 'visible' : 'hidden',
                position: 'absolute'
              }}
              className={cn(
                'pointer-events-none z-9999 w-max max-w-[calc(100vw-16px)]',
                className
              )}
            >
              <div className="relative rounded-md bg-foreground px-2.5 py-1.5 text-xs font-medium text-background shadow-md">
                {content}
                <div
                  style={{ left: coords?.arrowLeft }}
                  className={cn(
                    'absolute h-2 w-2 rotate-45 border-transparent bg-foreground',
                    {
                      '-bottom-1 -ml-1': coords?.position === 'top',
                      '-top-1 -ml-1': coords?.position === 'bottom',
                      '-right-1 top-1/2 -mt-1': coords?.position === 'left',
                      '-left-1 top-1/2 -mt-1': coords?.position === 'right'
                    }
                  )}
                />
              </div>
            </div>
          </Transition>,
          document.body
        )}
    </>
  )
}

