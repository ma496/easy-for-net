using Backend.ShareData.Entities.Base;

namespace Backend.Features.Identity.Core.Entities;

/// <summary>
/// Junction entity linking a <see cref="User"/> to a <see cref="Role"/>, representing the user's role memberships.
/// </summary>
[Audited(Account = nameof(UserId))]
public class UserRole : AuditableEntity
{
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;

    public Guid RoleId { get; set; }
    public Role Role { get; set; } = null!;
}