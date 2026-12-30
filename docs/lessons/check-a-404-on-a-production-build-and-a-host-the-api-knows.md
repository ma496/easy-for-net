---
scope: src/frontend/web
learned: 2026-12-22
---

# Check a 404 on a production build, on a host the API knows

`next dev` renders everything per request and answers a missing page 404 whatever the tree looks like,
so it proves nothing about the status or the CSP nonce a visitor gets. Check with `pnpm build` and
`next start`, and send a `Host` the API recognises (`app.localhost:3000`, `default.localhost:3000`
locally): on any other host the root layout renders the unknown-host view, which answers 200 on every
path and looks like a soft 404. `next start` does not proxy `/api`, so sign in at the API on :5000 with
that `Host` and reuse its cookies. A 200 with `noindex` and `NEXT_HTTP_ERROR_FALLBACK;404` in the body
means something streamed before `notFound()` ran: a `<Suspense>` or `loading.tsx` above the page, or
(multi-tenant) `App` rendering its loader on the server instead of the page.
