namespace Backend.Features.Tenancy.Core;

/// <summary>
/// Makes the changes to one tenant that are decided by a read followed by a write happen one at a time: the
/// seat limit, the first member's role and the last tenant administrator. Under read-committed isolation two
/// of them could otherwise each decide on what the other is about to change.
/// </summary>
[AllowOutside]
public interface ITenantLock
{
    /// <summary>
    /// Locks the tenants' rows until the transaction in progress ends, always in the same order so that two
    /// callers cannot deadlock.
    /// </summary>
    /// <param name="tenantIds">The tenants to lock.</param>
    /// <param name="cancellationToken">Token used to cancel the statement.</param>
    /// <returns>The tenants locked: one that is absent or deleted is left out.</returns>
    Task<List<Guid>> AcquireAsync(IReadOnlyCollection<Guid> tenantIds, CancellationToken cancellationToken = default);
}

/// <summary>
/// Default <see cref="ITenantLock"/>. It takes the database and nothing else, so any feature may depend on it.
/// </summary>
[NoDirectUse]
public class TenantLock(AppDbContext dbContext) : ITenantLock
{
    /// <inheritdoc />
    public async Task<List<Guid>> AcquireAsync(IReadOnlyCollection<Guid> tenantIds, CancellationToken cancellationToken = default)
    {
        // Outside a transaction the lock would end with the statement and protect nothing.
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("A tenant is locked inside a transaction.");
        }

        return tenantIds.Count == 0
            ? []
            : await dbContext.Database
                .SqlQuery<Guid>($"""SELECT "Id" FROM tenancy."Tenants" WHERE "Id" = ANY ({tenantIds.ToList()}) AND NOT "IsDeleted" ORDER BY "Id" FOR UPDATE""")
                .ToListAsync(cancellationToken);
    }
}