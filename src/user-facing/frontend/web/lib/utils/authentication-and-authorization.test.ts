import { describe, expect, it } from 'vitest'
import { Allow } from '@/allow'
import { canUploadFile, isAllowed, type AuthState } from './authentication-and-authorization'

const stateWithPermissions = (...permissions: string[]): AuthState => ({
  isAuthenticated: true,
  user: {
    id: 'user-id',
    username: 'user',
    email: 'user@example.com',
    roles: [
      {
        id: 'role-id',
        name: 'Admin',
        permissions: permissions.map((name) => ({ id: name, name, displayName: name })),
      },
    ],
  },
})

describe('isAllowed', () => {
  it('requires every requested permission', () => {
    expect(isAllowed(stateWithPermissions('User.View'), ['User.View', 'User.Delete'])).toBe(false)
    expect(isAllowed(stateWithPermissions('User.View', 'User.Delete'), ['User.View', 'User.Delete'])).toBe(true)
  })

  it('allows an authenticated user when no permission is required', () => {
    expect(isAllowed(stateWithPermissions(), [])).toBe(true)
  })

  it('refuses everything when nobody is signed in', () => {
    expect(isAllowed({ isAuthenticated: false, user: undefined }, [])).toBe(false)
  })
})

describe('canUploadFile', () => {
  it('needs File.Upload for a file that is not account-owned', () => {
    expect(canUploadFile(stateWithPermissions(), false)).toBe(false)
    expect(canUploadFile(stateWithPermissions(Allow.File_Delete), false)).toBe(false)
    expect(canUploadFile(stateWithPermissions(Allow.File_Upload), false)).toBe(true)
  })

  it('needs only a signed-in caller for an account-owned file', () => {
    expect(canUploadFile(stateWithPermissions(), true)).toBe(true)
  })

  it('refuses every upload when nobody is signed in', () => {
    const signedOut: AuthState = { isAuthenticated: false, user: undefined }
    expect(canUploadFile(signedOut, true)).toBe(false)
    expect(canUploadFile(signedOut, false)).toBe(false)
  })
})
