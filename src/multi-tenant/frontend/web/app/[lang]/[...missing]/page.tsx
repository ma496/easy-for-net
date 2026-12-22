import { notFound } from 'next/navigation'

/**
 * Every locale-prefixed path no other route matches. Without it Next answers such a path with its
 * prebuilt `_not-found` page, rendered at build time with no request and so with no CSP nonce on its
 * scripts, under the policy the proxy sent with a fresh one - every 404 would raise reports, and break
 * once the policy is enforced. Here the 404 renders per request, as `[lang]/not-found.tsx` inside the
 * root layout, so Next attaches the request's nonce. Any more specific route wins over a catch-all.
 */
export default function MissingPage(): never {
  notFound()
}
