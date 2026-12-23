/**
 * The identifier Next.js gives an error thrown on the server, which finds it in the server's logs, or
 * `null` when there is none (an error thrown in the browser). An error boundary is handed whatever was
 * thrown, so nothing is assumed about its shape. This is the only part of an error a screen may show.
 */
export function getErrorDigest(error: unknown): string | null {
  if (typeof error !== 'object' || error === null) return null
  const digest = (error as { digest?: unknown }).digest
  return typeof digest === 'string' && digest !== '' ? digest : null
}
