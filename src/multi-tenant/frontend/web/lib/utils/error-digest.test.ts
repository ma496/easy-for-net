import { describe, expect, it } from 'vitest'
import { getErrorDigest } from './error-digest'

describe('getErrorDigest', () => {
  it('reads the digest of a server error', () => {
    expect(getErrorDigest(Object.assign(new Error('secret'), { digest: '1234567890' }))).toBe('1234567890')
  })

  it.each([
    ['an error without one', new Error('secret')],
    ['a digest that is not a string', { digest: 42 }],
    ['an empty digest', { digest: '' }],
    ['a thrown string', 'secret'],
    ['null', null],
    ['undefined', undefined],
  ])('is null for %s', (_, error) => {
    expect(getErrorDigest(error)).toBeNull()
  })
})
