import { BaseDto, RequestBase, GenericAuditableDto, ListRequestDto, ListDto, SystemCreatedDto, BulkRequestDto, BulkResponseDto } from '@/store/api'

/** Request body for creating a new user, supplying credentials, profile fields, active flag, and assigned role ids. */
export interface UserCreateRequest extends RequestBase {
  username: string
  email: string
  password: string
  firstName?: string
  lastName?: string
  isActive: boolean
  roles: string[]
}

/** Response from the create-user endpoint, returning the new user's id, normalized identifiers, and assigned roles. */
export interface UserCreateResponse extends BaseDto<string> {
  username: string
  usernameNormalized: string
  email: string
  emailNormalized: string
  firstName?: string
  lastName?: string
  isActive: boolean
  roles: string[]
}

/** Request parameters for deleting a user by id. */
export interface UserDeleteRequest extends BaseDto<string>, RequestBase {}

/** Response from the delete-user endpoint, indicating success and an accompanying message. */
export interface UserDeleteResponse extends BaseDto<string> {
  success: boolean
  message: string
}

/** Request body for deleting many users. */
export interface UserBulkDeleteRequest extends BulkRequestDto<string>, RequestBase {}

/** Response from deleting many users: how many succeeded, and which were skipped and why. */
export interface UserBulkDeleteResponse extends BulkResponseDto<string> {}

/** Request body for activating or deactivating many users. */
export interface UserBulkSetActiveRequest extends BulkRequestDto<string>, RequestBase {
  isActive: boolean
}

/** Response from activating or deactivating many users: how many succeeded, and which were skipped and why. */
export interface UserBulkSetActiveResponse extends BulkResponseDto<string> {}

/** Request parameters for fetching a single user by id. */
export interface UserGetRequest extends BaseDto<string>, RequestBase {}

/** Response from the get-user endpoint, returning the user's profile, status, roles, and audit fields. */
export interface UserGetResponse extends GenericAuditableDto<string>, SystemCreatedDto {
  username: string
  usernameNormalized: string
  email: string
  emailNormalized: string
  firstName?: string
  lastName?: string
  isActive: boolean
  roles: string[]
}

/** Request parameters for the list-users endpoint, extending the standard list options with isActive/roleId filters. */
export interface UserListRequest extends ListRequestDto<string>, RequestBase {
  isActive?: boolean
  roleId?: string
}

/** Paged response of users returned by the list-users endpoint. */
export interface UserListResponse extends ListDto<UserListDto> {}

/** Summary representation of a user in list responses, with expanded role objects. */
export interface UserListDto extends GenericAuditableDto<string>, SystemCreatedDto {
  username: string
  usernameNormalized: string
  email: string
  emailNormalized: string
  firstName?: string
  lastName?: string
  isActive: boolean
  roles: UserRoleDto[]
}

/** Minimal role descriptor embedded in user list/detail responses. */
export interface UserRoleDto extends BaseDto<string> {
  name: string
}

/** Request body for updating a user's profile, active state, and assigned roles. */
export interface UserUpdateRequest extends BaseDto<string>, RequestBase {
  firstName?: string
  lastName?: string
  isActive: boolean
  roles: string[]
}

/** Response from the update-user endpoint, returning the persisted name, active state, and roles. */
export interface UserUpdateResponse extends BaseDto<string> {
  firstName?: string
  lastName?: string
  isActive: boolean
  roles: string[]
}

/** Response from the seats endpoint: how many accounts the tenant holds, and how many its plan allows (`null` when no limit applies). */
export interface UserSeatsResponse {
  used: number
  limit: number | null
}
