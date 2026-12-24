/** What an audit log entry says happened: a change to a record, or a security event. In the API's order. */
export enum AuditAction {
  Created = 'Created',
  Updated = 'Updated',
  Deleted = 'Deleted',
  SignedIn = 'SignedIn',
  SignInFailed = 'SignInFailed',
  LockedOut = 'LockedOut',
  SignedOut = 'SignedOut',
  SignedUp = 'SignedUp',
  PasswordChanged = 'PasswordChanged',
  PasswordReset = 'PasswordReset',
  EmailChangeRequested = 'EmailChangeRequested',
  EmailChangeConfirmed = 'EmailChangeConfirmed',
  SignInTicketRedeemed = 'SignInTicketRedeemed',
  TenantEntered = 'TenantEntered',
  TenantLeft = 'TenantLeft',
}
