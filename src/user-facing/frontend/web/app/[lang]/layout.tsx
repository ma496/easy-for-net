import { ProviderComponent, TranslationProvider, LocaleGuard, ThemeScript, TranslationReloader } from '@/components/layouts'
import { headers } from 'next/headers'
import { Inter, Instrument_Serif, JetBrains_Mono } from 'next/font/google'
import { getDictionary, i18nConfig, type Locale, getServerTranslation } from '@/i18n'
import { NONCE_HEADER } from '@/lib/security/content-security-policy'

import 'react-perfect-scrollbar/dist/css/styles.css'
import '../../styles/tailwind.css'

export async function generateMetadata({ params }: { params: Promise<{ lang: Locale }> }) {
  const { lang } = await params
  const brandName = (await getServerTranslation(lang, 'brand.name')) || 'Easy For Net'

  return {
    title: {
      template: `%s | ${brandName}`,
      default: brandName,
    },
  }
}

/** The app's typefaces (body, display headings, code), exposed as the CSS variables the design tokens in styles/tailwind.css read. */
const inter = Inter({ subsets: ['latin'], display: 'swap', variable: '--font-inter' })
const instrumentSerif = Instrument_Serif({ subsets: ['latin'], weight: '400', style: ['normal', 'italic'], display: 'swap', variable: '--font-instrument-serif' })
const jetBrainsMono = JetBrains_Mono({ subsets: ['latin'], display: 'swap', variable: '--font-jetbrains-mono' })

export async function generateStaticParams() {
  return i18nConfig.locales.map((locale) => ({ lang: locale }))
}

/**
 * Server-rendered root layout for every locale-prefixed route.
 * Loads the locale dictionary, applies the brand typefaces (Inter, Instrument Serif for display, JetBrains Mono), the saved theme and the served language's
 * direction (so a right-to-left page is right-to-left in its very first HTML), and wraps the tree in the
 * translation and Redux provider components - neither of which holds the page's content back.
 */
export default async function RootLayout({
  children,
  params,
}: {
  children: React.ReactNode
  params: Promise<{ lang: string }>
}) {
  const { lang } = await params
  // The proxy's per-request CSP nonce (see proxy.ts); absent on a request that is not an HTML page.
  const nonce = (await headers()).get(NONCE_HEADER) ?? undefined
  const dictionary = await getDictionary(lang as Locale)
  const servedLanguage = dictionary.languages.find((language) => language.code === dictionary.culture)

  return (
    <html lang={lang} dir={servedLanguage?.isRtl ? 'rtl' : 'ltr'} data-scroll-behavior="smooth" suppressHydrationWarning={true}>
      <head>
        <ThemeScript nonce={nonce} />
      </head>
      <body className={`${inter.variable} ${instrumentSerif.variable} ${jetBrainsMono.variable}`} suppressHydrationWarning={true}>
        <TranslationProvider dictionary={dictionary}>
          <LocaleGuard urlLocale={lang} servedCulture={dictionary.culture} defaultCulture={dictionary.defaultCulture} languages={dictionary.languages} />
          {process.env.NODE_ENV === 'development' && <TranslationReloader />}
          <ProviderComponent>{children}</ProviderComponent>
        </TranslationProvider>
      </body>
    </html>
  )
}
