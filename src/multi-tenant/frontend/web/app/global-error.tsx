'use client'

import { useEffect, useRef, useState } from 'react'
import { getErrorDigest } from '@/lib/utils/error-digest'

const TITLE = 'Something went wrong'

/**
 * The page's whole stylesheet: the app's own may not have loaded. The colours copy the tokens of
 * `styles/tailwind.css` and follow the system's preference, since reading the saved theme would take an
 * inline script. A constant, so nothing dynamic is ever written as CSS. The selectors outrank the app's
 * stylesheet, which stays on the page when the failure happened in the browser.
 */
const STYLES = `
html:root {
  color-scheme: light dark;
  --page: #f7f7f9;
  --text: #111118;
  --muted: #62626f;
  --accent: #5b5bd6;
  --on-accent: #ffffff;
  --outline: #85858f;
}
@media (prefers-color-scheme: dark) {
  html:root {
    --page: #09090b;
    --text: #ededf0;
    --muted: #a0a0ab;
    --accent: #7b7bf0;
    --on-accent: #0a0a14;
    --outline: #6b6b78;
  }
}
.global-error, .global-error * { box-sizing: border-box; margin: 0; }
.global-error {
  min-height: 100vh;
  background: var(--page);
  color: var(--text);
  font-family: system-ui, sans-serif;
  font-size: 16px;
  line-height: 1.6;
}
.global-error main { display: flex; min-height: 100vh; align-items: center; justify-content: center; padding: 24px; text-align: center; }
.global-error .column { width: 100%; max-width: 28rem; }
.global-error h1 { font-size: 24px; font-weight: 600; line-height: 1.3; outline: none; }
.global-error .message { margin-top: 12px; color: var(--muted); }
.global-error .actions { display: flex; flex-direction: column; gap: 8px; margin-top: 32px; }
.global-error .button {
  display: inline-flex;
  min-height: 44px;
  align-items: center;
  justify-content: center;
  border: 1px solid var(--outline);
  border-radius: 8px;
  padding: 8px 20px;
  background: transparent;
  color: var(--text);
  font: inherit;
  font-weight: 500;
  text-decoration: none;
  cursor: pointer;
}
.global-error .primary { border-color: var(--accent); background: var(--accent); color: var(--on-accent); }
.global-error .button:disabled { cursor: default; opacity: 0.6; }
.global-error .button:focus-visible { outline: 2px solid var(--accent); outline-offset: 2px; }
.global-error .reference { margin-top: 32px; color: var(--muted); font-size: 12px; }
.global-error bdi { display: block; margin-top: 4px; color: var(--text); font-family: ui-monospace, monospace; overflow-wrap: anywhere; user-select: all; }
@media (min-width: 640px) {
  .global-error .actions { flex-direction: row; justify-content: center; }
}
`

/**
 * Replaces the whole document when the root layout fails. The dictionary, the providers and the stylesheet may
 * be what failed, so it uses none of them: the text is fixed English on purpose, and everything it needs is in
 * this file. "Try again" loads the page anew rather than calling `retry`, which would keep the failed document.
 * It never shows the error's own message, name or stack.
 */
export default function GlobalError({ error }: { error: unknown }) {
  const titleRef = useRef<HTMLHeadingElement>(null)
  const [isReloading, setIsReloading] = useState(false)
  const digest = getErrorDigest(error)

  useEffect(() => {
    titleRef.current?.focus()
  }, [])

  const reload = () => {
    setIsReloading(true)
    window.location.reload()
  }

  return (
    <html lang="en" dir="ltr">
      <head>
        <title>{TITLE}</title>
        {/* Next.js leaves its own viewport tag out of this document. */}
        <meta name="viewport" content="width=device-width, initial-scale=1" />
        <meta name="color-scheme" content="light dark" />
        <style dangerouslySetInnerHTML={{ __html: STYLES }} />
      </head>
      <body className="global-error">
        <main>
          <div className="column">
            <h1 ref={titleRef} tabIndex={-1} aria-describedby="global-error-message">
              {TITLE}
            </h1>
            <p id="global-error-message" className="message">
              This page could not be shown. Trying again may fix it.
            </p>
            <div className="actions">
              <button type="button" className="button primary" disabled={isReloading} onClick={reload}>
                Try again
              </button>
              {/* A full load, not a client navigation: the app around this page is what failed. */}
              {/* eslint-disable-next-line @next/next/no-html-link-for-pages */}
              <a href="/" className="button">
                Go to home page
              </a>
            </div>
            {digest && (
              <p className="reference">
                If this keeps happening, send this reference to support:
                <bdi dir="ltr">{digest}</bdi>
              </p>
            )}
          </div>
        </main>
      </body>
    </html>
  )
}
