using Backend.Attributes;
using Backend.Features.Identity.Core.Entities;

namespace Backend.Features.Identity.Core;

/// <summary>
/// Decides whether the caller may change or delete an account. The endpoints for one account and for many
/// share these rules, so they cannot disagree about which accounts are protected.
/// </summary>
public interface IUserChangeRules
{
    /// <summary>
    /// Finds the reason an account may not be changed: it is system-created.
    /// </summary>
    /// <param name="user">The account being changed.</param>
    /// <param name="systemCreatedCode">The code a system-created account is refused with, which names the operation.</param>
    /// <returns>The code to refuse with, or <see langword="null"/> when the account may be changed.</returns>
    ErrorCode? FindRefusal(User user, ErrorCode systemCreatedCode);

    /// <summary>
    /// Loads the accounts a bulk request may change, tracked, and reports every other one as skipped. The
    /// first reason that applies is reported: the account does not exist, it is the caller's own, it is
    /// system-created.
    /// </summary>
    /// <param name="ids">The accounts named by the request, without repeats.</param>
    /// <param name="systemCreatedCode">The code a system-created account is skipped with, which names the operation.</param>
    /// <param name="response">The response the skipped accounts are added to.</param>
    /// <param name="cancellationToken">Token used to cancel the read.</param>
    /// <returns>The accounts that may be changed, in the order they were named.</returns>
    Task<List<User>> SelectChangeableAsync(IReadOnlyList<Guid> ids, ErrorCode systemCreatedCode, BulkResponseDto<Guid> response, CancellationToken cancellationToken = default);
}

/// <summary>
/// Default <see cref="IUserChangeRules"/>.
/// </summary>
[NoDirectUse]
public sealed class UserChangeRules(IUserService userService, ICurrentUserService currentUserService) : IUserChangeRules
{
    /// <inheritdoc />
    public ErrorCode? FindRefusal(User user, ErrorCode systemCreatedCode)
        => user.SystemCreated ? systemCreatedCode : null;

    /// <inheritdoc />
    public async Task<List<User>> SelectChangeableAsync(IReadOnlyList<Guid> ids, ErrorCode systemCreatedCode, BulkResponseDto<Guid> response, CancellationToken cancellationToken = default)
    {
        var callerId = currentUserService.GetCurrentUserId();
        var found = await userService.Users()
            .Where(account => ids.Contains(account.Id))
            .ToDictionaryAsync(account => account.Id, cancellationToken);

        var changeable = new List<User>();
        foreach (var id in ids)
        {
            if (!found.TryGetValue(id, out var account))
            {
                response.Skip(id, ErrorCodes.ReferencedRecordNotFound);
            }
            else if (id == callerId)
            {
                // Only in bulk: selecting everything must not lock the caller out.
                response.Skip(id, ErrorCodes.OwnAccountCannotBeChangedInBulk);
            }
            else if (FindRefusal(account, systemCreatedCode) is { } refusal)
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
}
