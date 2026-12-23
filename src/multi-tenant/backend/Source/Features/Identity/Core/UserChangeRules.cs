using Backend.Attributes;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Tenancy.Core;

namespace Backend.Features.Identity.Core;

/// <summary>
/// Decides whether the caller may change or delete an account it can see. The endpoints for one account and
/// for many share these rules, so they cannot disagree about which accounts are protected.
/// </summary>
public interface IUserChangeRules
{
    /// <summary>
    /// Finds the reason an account the caller read through <see cref="IUserService.TenantUsers"/> may not be
    /// changed: it is system-created, or it is shared with something beyond the tenant being acted in.
    /// </summary>
    /// <param name="user">The account being changed.</param>
    /// <param name="systemCreatedCode">The code a system-created account is refused with, which names the operation.</param>
    /// <param name="cancellationToken">Token used to cancel the read.</param>
    /// <returns>The code to refuse with, or <see langword="null"/> when the account may be changed.</returns>
    Task<ErrorCode?> FindRefusalAsync(User user, ErrorCode systemCreatedCode, CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads the accounts a bulk request may change, tracked, and reports every other one as skipped. The
    /// first reason that applies is reported: the caller cannot see the account, it is the caller's own,
    /// it is system-created, it is shared beyond the tenant being acted in.
    /// </summary>
    /// <param name="ids">The accounts named by the request, without repeats.</param>
    /// <param name="systemCreatedCode">The code a system-created account is skipped with, which names the operation.</param>
    /// <param name="response">The response the skipped accounts are added to.</param>
    /// <param name="cancellationToken">Token used to cancel the reads.</param>
    /// <returns>The accounts that may be changed, in the order they were named.</returns>
    Task<List<User>> SelectChangeableAsync(IReadOnlyList<Guid> ids, ErrorCode systemCreatedCode, BulkResponseDto<Guid> response, CancellationToken cancellationToken = default);
}

/// <summary>
/// Default <see cref="IUserChangeRules"/>.
/// </summary>
[NoDirectUse]
public sealed class UserChangeRules(IUserService userService,
                                    ICurrentUserService currentUserService,
                                    ITenantAuthorizationService tenantAuthorizationService,
                                    ITenantContext tenantContext) : IUserChangeRules
{
    /// <inheritdoc />
    public async Task<ErrorCode?> FindRefusalAsync(User user, ErrorCode systemCreatedCode, CancellationToken cancellationToken = default)
    {
        var refusals = await FindRefusalsAsync([user], systemCreatedCode, cancellationToken);
        return refusals.TryGetValue(user.Id, out var refusal) ? refusal : null;
    }

    /// <inheritdoc />
    public async Task<List<User>> SelectChangeableAsync(IReadOnlyList<Guid> ids, ErrorCode systemCreatedCode, BulkResponseDto<Guid> response, CancellationToken cancellationToken = default)
    {
        var callerId = currentUserService.GetCurrentUserId();

        // Tracking is asked for by name: inside a tenant the query reads the memberships without tracking,
        // and EF Core applies that to the whole query, so a change to these accounts would not be saved.
        var visible = await userService.TenantUsers()
            .AsTracking()
            .Where(account => ids.Contains(account.Id))
            .ToDictionaryAsync(account => account.Id, cancellationToken);
        var refusals = await FindRefusalsAsync(
            [.. visible.Values.Where(account => account.Id != callerId)], systemCreatedCode, cancellationToken);

        var changeable = new List<User>();
        foreach (var id in ids)
        {
            if (!visible.TryGetValue(id, out var account))
            {
                response.Skip(id, ErrorCodes.ReferencedRecordNotFound);
            }
            else if (id == callerId)
            {
                // Only in bulk: selecting everything must not lock the caller out.
                response.Skip(id, ErrorCodes.OwnAccountCannotBeChangedInBulk);
            }
            else if (refusals.TryGetValue(id, out var refusal))
            {
                response.Skip(id, refusal);
            }
            else
            {
                changeable.Add(account);
            }
        }

        return changeable;
    }

    private async Task<Dictionary<Guid, ErrorCode>> FindRefusalsAsync(IReadOnlyCollection<User> users, ErrorCode systemCreatedCode, CancellationToken cancellationToken)
    {
        var refusals = users
            .Where(user => user.SystemCreated)
            .ToDictionary(user => user.Id, _ => systemCreatedCode);

        var others = users.Where(user => !user.SystemCreated).Select(user => user.Id).ToList();
        foreach (var userId in await FindSharedAsync(others, cancellationToken))
        {
            refusals[userId] = ErrorCodes.UserSharedAcrossTenants;
        }

        return refusals;
    }

    /// <summary>
    /// Narrows accounts to the ones that reach beyond the tenant being acted in.
    /// </summary>
    /// <remarks>
    /// An account is one identity across every tenant it belongs to: deactivating or renaming it does so
    /// everywhere, and deleting it ends it everywhere. Administering one tenant is therefore not standing
    /// enough to do that to an account that also belongs to another tenant or holds a platform-scoped role -
    /// otherwise anyone who can create a tenant could add a member of somebody else's tenant to it and lock
    /// them out of theirs. Such an account is changed by its owner or from platform scope; what it may do
    /// inside this tenant stays administrable through the tenant's own membership surface.
    /// </remarks>
    private async Task<IReadOnlyCollection<Guid>> FindSharedAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken)
    {
        // A platform account acting in no tenant administers the platform's own accounts and is never
        // refused here; inside a tenant it is an actor of that tenant, refused as its administrators are.
        if (userIds.Count == 0 || (currentUserService.IsPlatform() && tenantContext.IsPlatformScope()))
        {
            return [];
        }

        // A caller acting in no tenant who is not a platform account administers no accounts at all, so
        // reaching this with no tenant means something above changed; it is refused rather than waved through.
        return tenantContext.CurrentTenantId is { } activeTenantId
            ? await tenantAuthorizationService.FindUsersReachingBeyondTenantAsync(userIds, activeTenantId, cancellationToken)
            : userIds;
    }
}
