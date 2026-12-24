using Backend.Features.Identity.Core.Entities;

namespace Backend.Features.Identity.Core;

/// <summary>
/// Names accounts for another slice's record of them, such as an audit entry about a membership.
/// </summary>
/// <remarks>
/// It answers for any account whatever the caller's scope, a platform account included. A tenant must never
/// see a platform account, so do not show or store a name where a tenant reads it without checking
/// <see cref="AccountName.IsPlatform"/> first.
/// </remarks>
[AllowOutside]
public interface IAccountNameLookup
{
    /// <summary>
    /// The names of the accounts asked for, read with at most one query. An account the context is tracking
    /// answers from there, because one created by the save in progress is not in the database yet.
    /// </summary>
    /// <param name="dbContext">The context to read through, inside whatever transaction it has open.</param>
    /// <param name="userIds">The accounts to name.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The names by account, without an entry for an account that does not exist.</returns>
    Task<IReadOnlyDictionary<Guid, AccountName>> FindAsync(AppDbContext dbContext, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default);
}

/// <summary>What an account is called, and whether a tenant may be told.</summary>
/// <param name="Username">The account's username.</param>
/// <param name="IsPlatform">Whether it is a platform account, which a tenant must not see.</param>
[AllowOutside]
public sealed record AccountName(string Username, bool IsPlatform);

/// <summary>EF Core-backed implementation of <see cref="IAccountNameLookup"/>.</summary>
[NoDirectUse]
public class AccountNameLookup : IAccountNameLookup
{
    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<Guid, AccountName>> FindAsync(AppDbContext dbContext, IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
    {
        var names = dbContext.ChangeTracker.Entries<User>()
            .Where(entry => userIds.Contains(entry.Entity.Id))
            .ToDictionary(entry => entry.Entity.Id, entry => new AccountName(entry.Entity.Username, entry.Entity.IsPlatform));

        var missing = userIds.Where(id => !names.ContainsKey(id)).Distinct().ToList();
        if (missing.Count > 0)
        {
            var stored = await dbContext.Users
                .AsNoTracking()
                .IgnoreQueryFilters()
                .Where(user => missing.Contains(user.Id))
                .Select(user => new { user.Id, user.Username, user.IsPlatform })
                .ToListAsync(cancellationToken);
            foreach (var user in stored)
            {
                names[user.Id] = new AccountName(user.Username, user.IsPlatform);
            }
        }

        return names;
    }
}
