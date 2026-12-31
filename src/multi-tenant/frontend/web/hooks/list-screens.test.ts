import { readFileSync, readdirSync } from 'node:fs'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { describe, expect, it } from 'vitest'

/**
 * Every list screen gets its request, its export and its table's props from `useListScreen`, and its filter
 * panel's draft from `useFilterDraft`, so a rule fixed there holds on all of them. A screen that builds one of
 * them itself would leave that. This is read from the source, because no screen is rendered here.
 */

const appDirectory = fileURLToPath(new URL('../app', import.meta.url))

const screens = readdirSync(appDirectory, { recursive: true, encoding: 'utf8' })
  .filter((file) => file.endsWith('.tsx'))
  .map((file) => ({ file, text: readFileSync(join(appDirectory, file), 'utf8') }))
  .filter(({ text }) => text.includes('<DataTableProvider'))

/** The screens whose source matches, by name. */
const matching = (pattern: RegExp) => screens.filter(({ text }) => pattern.test(text)).map(({ file }) => file)
const notMatching = (pattern: RegExp) => screens.filter(({ text }) => !pattern.test(text)).map(({ file }) => file)

/** A screen's `export` option, as written. */
const exportOptions = (text: string) => {
  const start = text.search(/\bexport:\s*\{/)
  return text.slice(start, text.indexOf('\n  })\n', start))
}

/** Whether an export names its sheet with a translation, and writes no header out. A row made elsewhere, by a function given `t`, is tested there. */
const isTranslated = (options: string) => {
  const row = options.match(/\brow:\s*\([^)]*\)\s*=>\s*([\s\S]*)$/)?.[1]
  return /\btitle:\s*t\('/.test(options) && row !== undefined && /\[t\('|\(t, /.test(row) && !/[{,]\s*('[^']*'|"[^"]*"|\w+)\s*:/.test(row)
}

describe('a list screen', () => {
  it('is among the files read, so a moved tree cannot pass this by being absent', () => {
    expect(screens.length).toBeGreaterThanOrEqual(6)
  })

  it('takes its request and its table from useListScreen', () => {
    expect(notMatching(/\buseListScreen\(/)).toEqual([])
    expect(notMatching(/<DataTableProvider\s[^>]*\{\.\.\.list\.table\}/)).toEqual([])
  })

  it('builds no request of its own from the address', () => {
    // A list hook may only be handed to useListScreen, or wrapped to give it options; the page and the sort are read there.
    expect(matching(/\burl\.(page|pageSize|sortField|sortDirection|pagination|sorting)\b/)).toEqual([])
    expect(matching(/\}\s*=\s*(url\s*$|useTableUrlState\()/m)).toEqual([])
  })

  it('writes no export of its own', () => {
    expect(matching(/\bexportData\b/)).toEqual([])
    expect(matching(/\buseLazy\w*ListQuery\(/)).toEqual([])
    expect(matching(/\bsetIsExporting\b/)).toEqual([])
  })

  it('names the sheet and the columns of its export in the language of the page', () => {
    const untranslated = screens.filter(({ text }) => /\bexport:\s*\{/.test(text) && !isTranslated(exportOptions(text))).map(({ file }) => file)

    expect(matching(/\bexport:\s*\{/).length).toBeGreaterThanOrEqual(3)
    expect(untranslated).toEqual([])
  })

  it.each([
    ["{ title: 'Roles', row: (role: RoleListDto) => ({ [t('a') || 'A']: role.name })", false],
    ["{ title: t('b') || 'Roles', row: (role: RoleListDto) => ({ Name: role.name })", false],
    ["{ title: t('b') || 'Roles', row: (role: RoleListDto) => ({ [t('a') || 'A']: role.name, 'User count': 1 })", false],
    ["{ title: t('b') || 'Roles', row: toRow", false],
    ["{ title: t('b') || 'Roles', row: (role: RoleListDto) => ({ [t('a') || 'A']: role.name })", true],
    ["{ title: t('b') || 'Log', row: (entry) => toRow(t, entry)", true],
  ])('reads whether %s is translated', (options, translated) => {
    expect(isTranslated(options)).toBe(translated)
  })

  it('keeps the draft of its filter panel in useFilterDraft', () => {
    expect(matching(/<\w+FilterPanel\b/).length).toBeGreaterThanOrEqual(3)
    expect(screens.filter(({ text }) => /<\w+FilterPanel\b/.test(text) && !/\buseFilterDraft\(/.test(text)).map(({ file }) => file)).toEqual([])
  })
})
