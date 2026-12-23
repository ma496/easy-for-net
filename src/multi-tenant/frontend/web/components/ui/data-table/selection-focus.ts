/** Marks the element DataTable renders around both of its layouts when selection is on. */
export const SELECTION_ROOT_ATTRIBUTE = 'data-selection-root'
/** Marks a bulk bar; the table and card layouts each render one and only the visible layout's can take focus. */
export const BULK_BAR_ATTRIBUTE = 'data-bulk-bar'
/** Marks a select-all checkbox, one per layout as well. */
export const SELECT_ALL_ATTRIBUTE = 'data-select-all'

/** The marked element of the layout on screen: the other layout is `display: none`, so it has no boxes. */
function findVisible(root: Element, attribute: string): HTMLElement | undefined {
  return [...root.querySelectorAll<HTMLElement>(`[${attribute}]`)].find((element) => element.getClientRects().length > 0)
}

/** Moves focus to the bulk bar of the table `from` is in (or is the root of), or to its select-all checkbox when nothing is selected any more. */
export function focusBulkBar(from: Element): void {
  const root = from.closest<HTMLElement>(`[${SELECTION_ROOT_ATTRIBUTE}]`)
  if (!root) return
  const bar = findVisible(root, BULK_BAR_ATTRIBUTE)
  if (bar) bar.focus({ preventScroll: true })
  else focusSelectAll(root)
}

/**
 * Whether clearing the selection may move focus: true while focus is on nothing, on the bulk bar, or in
 * the confirmation that has just closed; false once the user has gone elsewhere.
 */
export function ownsFocus(root: Element): boolean {
  const active = document.activeElement
  if (!active || active === document.body || active === root) return true
  return active.closest(`[${BULK_BAR_ATTRIBUTE}], .swal2-container`) !== null
}

/** Puts focus on the visible select-all checkbox, or on the table itself when that cannot take it. */
export function focusSelectAll(root: HTMLElement): void {
  const checkbox = findVisible(root, SELECT_ALL_ATTRIBUTE)
  const target = checkbox && !(checkbox as HTMLInputElement).disabled ? checkbox : root
  target.focus({ preventScroll: true })
}
