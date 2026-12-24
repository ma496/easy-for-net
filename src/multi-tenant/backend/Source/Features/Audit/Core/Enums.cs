namespace Backend.Features.Audit.Core;

/// <summary>
/// What an <see cref="Entities.AuditLog"/> entry says happened.
/// </summary>
[AllowOutside]
public enum AuditAction
{
    Created,
    Updated,
    Deleted
}
