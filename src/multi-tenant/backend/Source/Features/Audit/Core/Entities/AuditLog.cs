using Backend.ShareData.Entities.Base;

namespace Backend.Features.Audit.Core.Entities;

/// <summary>
/// One entry of the append-only audit log: who did what, to which record, and when. <see cref="AppDbContext"/>
/// refuses to update or delete an entry. A row with no <see cref="TenantId"/>
/// belongs to the platform's log.
/// </summary>
/// <remarks>
/// The actor and the record are copied rather than referenced, so an entry outlives both. The row carries
/// no audit fields of its own: whoever writes it sets every value, <see cref="CreatedAt"/> included.
/// </remarks>
[NotAudited("Is the audit log itself.")]
public class AuditLog : BaseEntity<Guid>, IMayHaveTenant
{
    public Guid? TenantId { get; set; }
    public DateTime CreatedAt { get; set; }
    public AuditAction Action { get; set; }

    /// <summary>The kind of record, as its entity type's name. <c>null</c> for an event about no record.</summary>
    public string? EntityType { get; set; }
    public string? EntityId { get; set; }

    /// <summary>The record's readable name when the entry was written.</summary>
    public string? EntityName { get; set; }

    /// <summary>The recorded values as a JSON object, stored as <c>jsonb</c>.</summary>
    public string? Changes { get; set; }

    /// <summary>The account that acted, or <c>null</c> when nobody was signed in.</summary>
    public Guid? ActorId { get; set; }
    public string? ActorName { get; set; }

    /// <summary>Whether the actor was a platform account, which a tenant's log must not identify.</summary>
    public bool ActorIsPlatform { get; set; }
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }
}
