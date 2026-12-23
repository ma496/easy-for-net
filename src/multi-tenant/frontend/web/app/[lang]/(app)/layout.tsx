import { MainContainer, MainContent, ScrollToTop, Sidebar } from '@/components/layouts'
import { SkipLink } from '../_components/skip-link'

/**
 * Server-rendered layout for the (app) route group, providing the authenticated app shell (a skip link past the sidebar and header to the page's `<main>`, sidebar, header, content column, scroll-to-top).
 */
export default function DefaultLayout({ children }: { children: React.ReactNode }) {
  return (
    <MainContainer>
      <SkipLink />
      <ScrollToTop />
      <Sidebar />
      <MainContent>{children}</MainContent>
    </MainContainer>
  )
}
