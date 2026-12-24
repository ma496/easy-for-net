using Backend.Features.Tenancy.Core.Entities;

namespace Backend.Features.Tenancy.Core;

/// <summary>
/// Says which accounts belong to a tenant, for the audit log: while a save is in progress, or when all that
/// is known of the tenant is the name an address or a request gave.
/// </summary>
/// <remarks>
/// Any other question about who belongs to a tenant is <see cref="ITenantMembershipQuery"/>'s, which sees
/// only what is stored.
/// </remarks>
[AllowOutside]
public interface ITenantMemberLookup
{
    /// <summary>
    /// The accounts that are members of the tenant before the save in progress or after it, so that a
    /// membership the save adds counts, and so does one it removes. Read with at most one query.
    /// </summary>
    /// <param name="dbContext">The context being saved, read inside whatever transaction it has open.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="userIds">The accounts asked about.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The ones of <paramref name="userIds"/> that are members.</returns>
    Task<IReadOnlySet<Guid>> FindMembersAsync(AppDbContext dbContext, Guid tenantId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// The tenant an identifier names, only when the account is its member. Always one query, whether or not
    /// the tenant or the account exists.
    /// </summary>
    /// <param name="dbContext">The context to read through.</param>
    /// <param name="tenantIdentifier">The identifier, as it was given.</param>
    /// <param name="userId">The account asked about.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The tenant, or <see langword="null"/>.</returns>
    Task<Guid?> FindTenantOfMemberAsync(AppDbContext dbContext, string tenantIdentifier, Guid userId, CancellationToken cancellationToken = default);
}

/// <summary>EF Core-backed implementation of <see cref="ITenantMemberLookup"/>.</summary>
[NoDirectUse]
public class TenantMemberLookup : ITenantMemberLookup
{
    /// <inheritdoc />
    public async Task<IReadOnlySet<Guid>> FindMembersAsync(AppDbContext dbContext, Guid tenantId, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
    {
        var members = dbContext.ChangeTracker.Entries<TenantMembership>()
            .Where(entry => entry.State == EntityState.Added
                            && entry.Entity.TenantId == tenantId
                            && userIds.Contains(entry.Entity.UserId))
            .Select(entry => entry.Entity.UserId)
            .ToHashSet();

        // A membership the save removes is still a live row in the database, so this finds it too.
        var missing = userIds.Where(id => !members.Contains(id)).Distinct().ToList();
        if (missing.Count > 0)
        {
            members.UnionWith(await dbContext.TenantMemberships
                .AsNoTracking()
                .AcrossAllTenants()
                .Where(membership => membership.TenantId == tenantId && missing.Contains(membership.UserId))
                .Select(membership => membership.UserId)
                .ToListAsync(cancellationToken));
        }

        return members;
    }

    /// <inheritdoc />
    public Task<Guid?> FindTenantOfMemberAsync(AppDbContext dbContext, string tenantIdentifier, Guid userId, CancellationToken cancellationToken = default)
    {
        var normalizedIdentifier = tenantIdentifier.Trim().ToLowerInvariant();

        return dbContext.Tenants
            .AsNoTracking()
            .AcrossAllTenants()
            .Where(tenant => tenant.IdentifierNormalized == normalizedIdentifier
                             && dbContext.TenantMemberships.AcrossAllTenants()
                                 .Any(membership => membership.TenantId == tenant.Id && membership.UserId == userId))
            .Select(tenant => (Guid?)tenant.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }
}
