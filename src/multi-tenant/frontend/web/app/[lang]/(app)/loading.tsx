import { AppLoading } from '@/components/layouts'

/**
 * Server-rendered loading UI shown while a screen of the signed-in app is resolving, in the shell's
 * content column (sized to it, so the page does not scroll and the footer stays put).
 * It lives in the route group rather than on `[lang]`: a loading boundary there would wrap the
 * `[...missing]` catch-all too, starting the response before its `notFound()` and turning every 404
 * into a 200 (`(auth)/loading.tsx` is the same for the account flows).
 */
const loading = () => {
  return <AppLoading fill="content" />
}

export default loading
