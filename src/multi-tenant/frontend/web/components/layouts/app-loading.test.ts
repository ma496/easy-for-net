import { readFileSync } from 'node:fs'
import { describe, expect, it } from 'vitest'
import { appLoadingVariants } from './app-loading'

describe('appLoadingVariants', () => {
  it('fills the window and paints the background by default, for the bootstrapping app', () => {
    expect(appLoadingVariants()).toContain('h-screen')
    expect(appLoadingVariants()).toContain('bg-background')
  })

  // Inside the shell the loader sits under the header and inside the content padding: a window-tall
  // one there grows the page past the window, scrolls it and moves the footer on every navigation.
  it('sizes to the content column inside the app shell, painting nothing over it', () => {
    const content = appLoadingVariants({ fill: 'content' })

    expect(content).not.toContain('h-screen')
    expect(content).not.toContain('bg-background')
    expect(content).toContain('min-h-[50vh]')
  })

  it("is what the signed-in shell's loading state renders", () => {
    const source = readFileSync(new URL('../../app/[lang]/(app)/loading.tsx', import.meta.url), 'utf8')

    expect(source).toContain('<AppLoading fill="content" />')
  })
})
