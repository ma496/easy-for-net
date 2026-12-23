/**
 * Shows `title` in the browser tab until the returned function is called, and then restores the last title
 * anyone else wrote. Next.js may write a page's own title after ours when the page was streaming, so the
 * title is watched and put back.
 *
 * What was written is compared as the browser reports it: `document.title` collapses runs of whitespace, so
 * comparing with `title` itself would never match for a text such as `Acme  Ltd`, and putting it back would
 * trigger the watcher again without end.
 */
export function holdDocumentTitle(title: string): () => void {
  let previousTitle = document.title
  document.title = title
  const shownTitle = document.title

  const observer = new MutationObserver(() => {
    if (document.title === shownTitle) return
    previousTitle = document.title
    document.title = title
  })
  observer.observe(document.head, { childList: true, subtree: true, characterData: true })

  return () => {
    observer.disconnect()
    if (document.title === shownTitle) document.title = previousTitle
  }
}
