import { describe, expect, it } from 'vitest'
import { authUrls } from './auth-urls'
import { navItems, type NavItem } from './nav-items'
import { searchableItems } from './searchable-items'

/** The menu entries that need no permission of their own, only the gate of the area they are in. */
const withoutOwnPermission = [
  '/admin/notifications',
  '/admin/notifications/{id}',
  // efn:examples:start
  '/admin/ui/form-elements',
  '/admin/ui/buttons',
  '/admin/ui/cards',
  '/admin/ui/date-picker',
  '/admin/ui/date-view',
  '/admin/ui/treeview',
  '/admin/ui/file-upload',
  '/admin/ui/tooltips',
  // efn:examples:end
]

const addressesOf = (items: NavItem[]): string[] => items.flatMap((item) => [...(item.url === undefined ? [] : [item.url]), ...addressesOf(item.children ?? [])])

/** Every address in the menu entries, hidden ones included. */
const menuAddresses = addressesOf(navItems.flatMap((entry) => ('items' in entry ? entry.items : [entry])))
const registeredAddresses = authUrls.map((authUrl) => authUrl.url)

describe('the files that declare screens', () => {
  it('have a menu entry for every search entry', () => {
    expect(searchableItems.map((item) => item.url).filter((url) => !menuAddresses.includes(url))).toEqual([])
  })

  it('have a menu entry for every registered screen', () => {
    expect(registeredAddresses.filter((url) => !menuAddresses.includes(url))).toEqual([])
  })

  it('register every menu entry, unless it is listed as needing no permission of its own', () => {
    expect(menuAddresses.filter((url) => !registeredAddresses.includes(url) && !withoutOwnPermission.includes(url))).toEqual([])
  })
})
