using Backend.Features.Tenancy.Core;

namespace Backend.Features.Identity.Core;

/// <summary>
/// Keeps every tenant that has a tenant administrator from losing its last one. A change able to take one
/// away - to an account, a membership, a role or what a role grants - is made through here.
/// </summary>
/// <remarks>
/// <para>
/// The change is made in a transaction of its own that holds the tenants' rows locked, so two changes cannot
/// each count on the administrator the other is taking away. A refused change, or one that throws, is rolled
/// back and leaves this scope's <see cref="AppDbContext"/> tracking nothing. For a refused one the caller
/// refuses the request with <see cref="ErrorCodes.LastTenantAdministrator"/>. Sessions are ended after this
/// returns, once the change has committed.
/// </para>
/// <para>
/// A tenant that has no administrator already is not held to having one, a suspended tenant is held to it and a
/// deleted one is not. Whoever asks gets the same answer, a platform administrator included.
/// </para>
/// <para>
/// An account joining a tenant at the very moment it is deleted or deactivated is not seen: its memberships are
/// read before the tenants are locked. Locking the account as well would deadlock with a change to its roles.
/// </para>
/// </remarks>
[AllowOutside]
public interface ITenantAdministrationGuard
{
    /// <summary>
    /// Makes a change confined to one tenant: to a member's roles, a membership, a role or a role's grants.
    /// </summary>
    /// <param name="tenantId">The tenant, or <see langword="null"/> for the platform, whose own roles administer no tenant.</param>
    /// <param name="change">Makes the change and saves it.</param>
    /// <param name="cancellationToken">Token used to cancel the reads and the transaction.</param>
    /// <returns><see langword="false"/> when the change was refused.</returns>
    Task<bool> TryChangeTenantAsync(Guid? tenantId, Func<Task> change, CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes a change to an account, checked in every tenant the account is a member of.
    /// </summary>
    /// <param name="userId">The account being changed.</param>
    /// <param name="change">Makes the change and saves it.</param>
    /// <param name="cancellationToken">Token used to cancel the reads and the transaction.</param>
    /// <returns><see langword="false"/> when the change was refused.</returns>
    Task<bool> TryChangeAccountAsync(Guid userId, Func<Task> change, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes or deactivates many accounts, leaving out each one that would be the last administrator of a
    /// tenant once the accounts named before it are gone.
    /// </summary>
    /// <param name="userIds">The accounts, in the order they are to go.</param>
    /// <param name="withdraw">Deletes or deactivates the accounts it is given, and no others, and saves.</param>
    /// <param name="cancellationToken">Token used to cancel the reads and the transaction.</param>
    /// <returns>The accounts left out, in the order they were named.</returns>
    Task<IReadOnlyList<Guid>> WithdrawAccountsAsync(IReadOnlyList<Guid> userIds, Func<IReadOnlyList<Guid>, Task> withdraw, CancellationToken cancellationToken = default);
}

/// <summary>
/// Default <see cref="ITenantAdministrationGuard"/>.
/// </summary>
[NoDirectUse]
public class TenantAdministrationGuard(AppDbContext dbContext, ITenantLock tenantLock) : ITenantAdministrationGuard
{
    /// <summary>
    /// The permission that makes its holder a tenant administrator: replacing a member's roles is the one
    /// operation that can put administration back into anybody's hands.
    /// </summary>
    private const string TenantAdministrationPermission = Allow.TenantMember_UpdateRoles;

    /// <inheritdoc />
    public Task<bool> TryChangeTenantAsync(Guid? tenantId, Func<Task> change, CancellationToken cancellationToken = default)
        => TryChangeAsync(tenantId is { } id ? [id] : [], change, cancellationToken);

    /// <inheritdoc />
    public async Task<bool> TryChangeAccountAsync(Guid userId, Func<Task> change, CancellationToken cancellationToken = default)
        => await TryChangeAsync(await TenantsOfAsync([userId], cancellationToken), change, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<Guid>> WithdrawAccountsAsync(IReadOnlyList<Guid> userIds, Func<IReadOnlyList<Guid>, Task> withdraw, CancellationToken cancellationToken = default)
    {
        var tenantIds = await TenantsOfAsync(userIds, cancellationToken);

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var administrators = await LockAndReadAdministratorsAsync(tenantIds, cancellationToken);
        var administeredTenantIds = administrators.Keys.ToList();

        var kept = new List<Guid>();
        foreach (var userId in userIds)
        {
            var administered = administrators.Values.Where(holders => holders.Contains(userId)).ToList();
            if (administered.Any(holders => holders.Count == 1))
            {
                kept.Add(userId);
                continue;
            }

            administered.ForEach(holders => holders.Remove(userId));
        }

        await withdraw([.. userIds.Except(kept)]);

        // The accounts left out make this certain, unless the callback changed more than it was given.
        if ((await ReadAdministratorsAsync(administeredTenantIds, cancellationToken)).Count < administeredTenantIds.Count)
        {
            throw new InvalidOperationException("Accounts were withdrawn that leave a tenant with no tenant administrator.");
        }

        await transaction.CommitAsync(cancellationToken);
        return kept;
    }

    private async Task<bool> TryChangeAsync(List<Guid> tenantIds, Func<Task> change, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var before = await LockAndReadAdministratorsAsync(tenantIds, cancellationToken);

        try
        {
            await change();
        }
        catch
        {
            // The transaction is rolled back as it is disposed; what it would have written goes with it, so that
            // no later save stores it.
            dbContext.ChangeTracker.Clear();
            throw;
        }

        // Read back rather than worked out from the change, so what a change does to administration is known in
        // no second place.
        var after = await ReadAdministratorsAsync([.. before.Keys], cancellationToken);
        if (before.Keys.Any(tenantId => !after.ContainsKey(tenantId)))
        {
            await transaction.RollbackAsync(cancellationToken);
            dbContext.ChangeTracker.Clear();
            return false;
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// The tenants the accounts are members of, not only the ones they administer: one may be made an
    /// administrator before the lock is taken.
    /// </summary>
    private async Task<List<Guid>> TenantsOfAsync(IReadOnlyList<Guid> userIds, CancellationToken cancellationToken)
        => await dbContext.TenantMemberships
            .AsNoTracking()
            .AcrossAllTenants()
            .Where(membership => userIds.Contains(membership.UserId))
            .Select(membership => membership.TenantId!.Value)
            .Distinct()
            .ToListAsync(cancellationToken);

    /// <summary>
    /// Locks the tenants and reads the administrators of the ones that are not deleted.
    /// </summary>
    private async Task<Dictionary<Guid, HashSet<Guid>>> LockAndReadAdministratorsAsync(List<Guid> tenantIds, CancellationToken cancellationToken)
        => await ReadAdministratorsAsync(await tenantLock.AcquireAsync(tenantIds, cancellationToken), cancellationToken);

    /// <summary>
    /// The administrators of each tenant that has any. The soft-delete filter stays in force, so a deleted
    /// account, role or membership makes nobody one.
    /// </summary>
    private async Task<Dictionary<Guid, HashSet<Guid>>> ReadAdministratorsAsync(List<Guid> tenantIds, CancellationToken cancellationToken)
    {
        if (tenantIds.Count == 0)
        {
            return [];
        }

        var administrators = await (
                from membership in dbContext.TenantMemberships.AsNoTracking().AcrossAllTenants()
                join account in dbContext.Users on membership.UserId equals account.Id
                join assignment in dbContext.UserRoles on account.Id equals assignment.UserId
                join role in dbContext.Roles.AcrossAllTenants() on assignment.RoleId equals role.Id
                where tenantIds.Contains(membership.TenantId!.Value)
                      && role.TenantId == membership.TenantId
                      && account.IsActive
                      && role.RolePermissions.Any(grant => grant.Permission.Name == TenantAdministrationPermission)
                select new { TenantId = membership.TenantId!.Value, membership.UserId })
            .Distinct()
            .ToListAsync(cancellationToken);

        return administrators
            .GroupBy(row => row.TenantId, row => row.UserId)
            .ToDictionary(group => group.Key, group => group.ToHashSet());
    }
}