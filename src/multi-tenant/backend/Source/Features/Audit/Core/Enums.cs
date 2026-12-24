namespace Backend.Features.Audit.Core;

/// <summary>
/// What an <see cref="Entities.AuditLog"/> entry says happened: a change to a record, or a security event.
/// It is stored by name, so a member is never renamed.
/// </summary>
[AllowOutside]
public enum AuditAction
{
    Created,
    Updated,
    Deleted,

    // Security events, recorded through IAuditRecorder.
    SignedIn,
    SignInFailed,
    LockedOut,
    SignedOut,
    SignedUp,
    PasswordChanged,
    PasswordReset,
    EmailChangeRequested,
    EmailChangeConfirmed,
    SignInTicketRedeemed,
    TenantEntered,
    TenantLeft
}
