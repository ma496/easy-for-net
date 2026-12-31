import { readFileSync, readdirSync } from 'node:fs'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { describe, expect, it } from 'vitest'

/**
 * A list request with `all: true` is an export to the API: it skips paging, and the API allows each
 * user only a few of them a minute (the `export` rate limit). Only a table's export button may send
 * one, and `useListScreen` is what sends it. A picker, a filter or anything else that loads on its own would run into that limit in ordinary
 * use and answer 429, so it asks for a page instead. This is read from the source, because no screen
 * is rendered here.
 */

/** The web root, so a file can be read by the path it is written under. */
const webDirectory = fileURLToPath(new URL('../..', import.meta.url))

/** Directories that are not the app's own source. */
const skippedDirectories = new Set(['node_modules', 'public', 'coverage'])

/** Every source file of the web app, tests excluded. */
const sourceFiles = (relativeDirectory = ''): string[] =>
  readdirSync(join(webDirectory, relativeDirectory), { withFileTypes: true }).flatMap((entry) => {
    const relative = relativeDirectory ? `${relativeDirectory}/${entry.name}` : entry.name
    if (entry.isDirectory()) return skippedDirectories.has(entry.name) || entry.name.startsWith('.') ? [] : sourceFiles(relative)
    return /\.(ts|tsx)$/.test(entry.name) && !/\.test\.tsx?$/.test(entry.name) && !entry.name.endsWith('.d.ts') ? [relative] : []
  })

const sources = sourceFiles().map((file) => ({ file, text: readFileSync(join(webDirectory, file), 'utf8') }))

/** Files that ask a list endpoint for every row. */
const askingForAll = sources.filter(({ text }) => /\ball\s*:\s*true\b/.test(text)).map(({ file }) => file)

describe('list requests for every row', () => {
  it('reads the source it is meant to be checking, so a moved tree cannot pass this by being absent', () => {
    expect(sources.length).toBeGreaterThan(100)
    expect(sources.some(({ file }) => file === 'app/[lang]/(app)/(identity)/users/_components/user-filter-panel.tsx')).toBe(true)
  })

  it("are sent by the export of useListScreen and nothing else", () => {
    expect(askingForAll).toEqual(['hooks/use-list-screen.ts'])
  })

  it('are sent there only once an export is asked for', () => {
    const { text } = sources.find(({ file }) => file === 'hooks/use-list-screen.ts')!

    expect(text.match(/\ball\s*:\s*true\b/g)).toHaveLength(1)
    expect(text.search(/\ball\s*:\s*true\b/)).toBeGreaterThan(text.indexOf('const onExport'))
  })
})
