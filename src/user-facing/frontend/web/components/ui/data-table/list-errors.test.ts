import { readFileSync, readdirSync } from 'node:fs'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { describe, expect, it } from 'vitest'

/**
 * The provider takes no rows and a zero count for a page that was just emptied, and goes back to an
 * earlier one. A list that failed to load looks the same, so its screen either returns before the
 * provider or passes no count. This is read from the source, because no screen is rendered here.
 */

const appDirectory = fileURLToPath(new URL('../../../app', import.meta.url))

const tables = readdirSync(appDirectory, { recursive: true, encoding: 'utf8' })
  .filter((file) => file.endsWith('.tsx'))
  .map((file) => ({ file, text: readFileSync(join(appDirectory, file), 'utf8') }))
  .filter(({ text }) => text.includes('<DataTableProvider'))

describe('a list that failed to load', () => {
  it('is checked in the tables there are, so a moved tree cannot pass this by being absent', () => {
    expect(tables.length).toBeGreaterThanOrEqual(6)
  })

  it('keeps its page', () => {
    const moving = tables
      .filter(({ text }) => {
        const beforeProvider = text.slice(0, text.indexOf('<DataTableProvider'))
        return !/^  if \(\w*error\) (\{\s*)?return\b/im.test(beforeProvider) && !text.includes('rowCount={error ? undefined : ')
      })
      .map(({ file }) => file)

    expect(moving).toEqual([])
  })
})
