import { describe, expect, it } from 'vitest'
import { getMatchedAuthUrl } from './auth-urls'
import { navItems, type NavItemGroup } from './nav-items'
import { searchableItems } from './searchable-items'

/** The administration group of the sidebar, as the addresses it lists in order. */
const administration = (navItems.find((item) => item.title === 'navigation.administration') as NavItemGroup).items.map((item) => item.url)

describe('the audit log', () => {
  it('sits between the settings and the notifications in the sidebar', () => {
    const position = administration.indexOf('/settings')

    expect(position).toBeGreaterThanOrEqual(0)
    expect(administration.slice(position, position + 3)).toEqual(['/settings', '/audit-log', '/notifications'])
  })

  it('is offered by the global search', () => {
    expect(searchableItems).toContainEqual({ title: 'search.auditLog', url: '/audit-log' })
  })

  it('is hidden from both without its permission, since its address names one', () => {
    expect(getMatchedAuthUrl('/audit-log')?.permissions).toContain('AuditLog.View')
  })
})
