import { readFileSync } from 'node:fs'
import { describe, expect, it } from 'vitest'

const read = (path: string) => readFileSync(new URL(path, import.meta.url), 'utf8')

// Headless UI already turns "start" and "end" with the reading direction, so a switch on it turns the menu twice.
describe('menu anchors', () => {
  it.each(['./row-actions.tsx', './export-button.tsx', './bulk-bar.tsx'])('opens the menu of %s at the end of its button in both directions', (file) => {
    const anchors = read(file).match(/anchor=.*/g) ?? []

    expect(anchors).toHaveLength(1)
    expect(anchors[0]).toContain('bottom end')
    expect(anchors[0]).not.toMatch(/rtl/i)
  })
})
