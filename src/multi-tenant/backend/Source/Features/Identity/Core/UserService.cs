using Backend.Attributes;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Tenancy.Core;

namespace Backend.Features.Identity.Core;

/// <summary>
/// Defines CRUD and lookup operations for <see cref="User"/> entities, including password management and role assignment.
/// </summary>
/// <remarks>
/// An account belongs to no tenant of its own - one account is one identity across every tenant - so the lookups
/// by identifier, username and email answer platform-wide, which is what lets a caller sign in before any tenant
/// has been established. What a tenant scopes is everything hung off the account: the roles and permissions it
/// holds are read for one named tenant and no other, and the accounts a caller may administer are the ones holding
/// an active membership of the tenant being acted in.
/// </remarks>
public interface IUserService
{
    Task<User?> GetByIdAsync(Guid id);
    Task<User?> GetByUsernameAsync(string username);
    Task<User?> GetByEmailAsync(string email);

    /// <summary>
    /// Every user account, restricted by no tenant. This is the platform-wide set, and the set a
    /// platform administrator is entitled to; a caller administering accounts from inside a tenant
    /// reads <see cref="TenantUsers"/> instead.
    /// </summary>
    /// <returns>A composable query over every account.</returns>
    IQueryable<User> Users();

    /// <summary>
    /// The accounts the caller may administer right now: the non-platform accounts holding an active
    /// membership of the tenant being acted in, or the platform's own accounts while acting in no tenant.
    /// Lists, searches and counts all narrow from this one query, so none of them can forget the
    /// restriction and none of them can disagree about it.
    /// </summary>
    /// <returns>A composable query over the accounts the caller may administer.</returns>
    /// <remarks>
    /// Acting in no tenant is not an error here, it is an empty set: a membership always names a
    /// tenant, so a caller whose scope is the platform rather than a tenant holds no accounts to
    /// administer and reads none. A caller with no scope established at all - work outside a request
    /// that never named the tenant it acts for - fails with
    /// <see cref="TenantScopeNotEstablishedException"/> rather than quietly reading nothing.
    /// </remarks>
    IQueryable<User> TenantUsers();

    /// <summary>
    /// Creates an account with the supplied password and, when the caller is acting inside a tenant,
    /// grants the new account an active membership of that tenant in the same transaction, so an
    /// administrator never creates an account they cannot then see.
    /// </summary>
    /// <param name="user">The account to create, carrying any role assignments it is to start with.</param>
    /// <param name="password">The initial password, hashed before it is stored.</param>
    /// <returns>The created account.</returns>
    /// <remarks>
    /// No membership is written when the caller is acting in no tenant: self-service sign-up creates
    /// a global account that joins nothing, and the seeder runs before any tenant exists at all.
    /// </remarks>
    Task<User> CreateAsync(User user, string password);

    /// <summary>
    /// Saves what was changed on a loaded account, and nothing else: a column the caller left alone is not
    /// written, so a change somebody else made to it since the account was read survives. The lockout columns
    /// are never written from here.
    /// </summary>
    /// <param name="user">The account, as loaded by this unit of work and then changed.</param>
    /// <exception cref="InvalidOperationException">The account was not loaded by this unit of work, so what changed on it is unknown.</exception>
    Task UpdateAsync(User user);
    Task DeleteAsync(Guid id);
    Task DeleteAsync(User user);
    Task<bool> ValidatePasswordAsync(User user, string password);

    Task AssignRoleAsync(Guid userId, Guid roleId);

    /// <summary>
    /// Replaces the platform roles an account holds, as part of a change the caller is already making through
    /// <see cref="ITenantAdministrationGuard"/>. A member's roles in a tenant are replaced by
    /// <see cref="ITenantMembershipService.ReplaceRolesWithinChangeAsync"/> instead.
    /// </summary>
    /// <param name="userId">The account.</param>
    /// <param name="roleIds">The platform roles it is to hold, and no others.</param>
    /// <param name="seenRoleIds">The platform roles it held when the caller first read them.</param>
    /// <param name="cancellationToken">Token used to cancel the reads and the writes.</param>
    /// <returns>What became of it. On anything but <see cref="RoleReplacementOutcome.Applied"/> nothing was written, and the caller abandons its change.</returns>
    /// <exception cref="InvalidOperationException">No transaction is open.</exception>
    /// <remarks>
    /// It locks the account's row until the transaction ends. Any tenant rows the change needs are locked before
    /// it is called, never after: the opposite order can deadlock. When it changes the roles it saves the
    /// context, whatever else the caller has changed on it included.
    /// </remarks>
    Task<RoleReplacementOutcome> ReplacePlatformRolesAsync(Guid userId, IReadOnlyCollection<Guid> roleIds, IReadOnlyCollection<Guid> seenRoleIds, CancellationToken cancellationToken = default);
    Task<bool> IsInRoleAsync(Guid userId, Guid roleId);
    Task<User> UpdatePasswordAsync(User user, string password);
    Task UpdateLastSigninAsync(Guid userId);
}

/// <summary>
/// EF Core-backed implementation of <see cref="IUserService"/> that manages users, their passwords, and role memberships.
/// </summary>
/// <remarks>
/// Every read here that concerns a tenant relaxes tenant restriction by name and states the tenant it
/// means in its own predicate, because the tenant asked about is not always the one being acted in -
/// sign-in resolves a session's roles before any scope exists, and a platform administrator reads
/// accounts from outside every tenant. The soft-delete filter stays in force throughout, so a deleted
/// role grants nothing and a removed membership places nobody.
/// </remarks>
[NoDirectUse]
public class UserService(AppDbContext dbContext,
                         IPasswordHasher passwordHasher,
                         ITenantContext tenantContext,
                         ITenantMembershipQuery tenantMembershipQuery) : IUserService
{
    public async Task<User?> GetByIdAsync(Guid id)
    {
        return await dbContext.Users.FindAsync(id);
    }

    public async Task<User?> GetByUsernameAsync(string username)
    {
        return await dbContext.Users.FirstOrDefaultAsync(u => u.UsernameNormalized == username.ToLowerInvariant());
    }

    public async Task<User?> GetByEmailAsync(string email)
    {
        return await dbContext.Users.FirstOrDefaultAsync(u => u.EmailNormalized == email.ToLowerInvariant());
    }

    /// <inheritdoc />
    public IQueryable<User> Users()
    {
        return dbContext.Users;
    }

    /// <inheritdoc />
    public IQueryable<User> TenantUsers()
    {
        // Acting in no tenant, the accounts administered are the platform's own - the ones the account
        // tier marks as such. It is a scope test rather than a question about the caller: what reaches
        // this point in platform scope is already a caller the tenant requirement admitted there, and
        // which accounts platform scope is about does not depend on who is asking.
        if (tenantContext.IsPlatformScope())
        {
            return Users().Where(account => account.IsPlatform);
        }

        // Read once, outside the expression, so the tenant the restriction means is fixed here rather
        // than re-read while the query is translated - and so a scope that was never established fails
        // at the call rather than somewhere inside a deferred query.
        var activeTenantId = tenantContext.CurrentTenantId;

        // Who belongs to a tenant is the tenancy slice's question, asked here through the contract it
        // publishes rather than by reading its rows: the membership row never crosses into identity,
        // only the identifiers. The answer is still an unexecuted query, so it composes into the one
        // below and the database settles both halves at once - and platform scope, which names no
        // tenant, matches no membership at all.
        var memberUserIds = tenantMembershipQuery.MemberUserIds(activeTenantId);

        // A platform account may hold a membership of the tenant, but it is administered from platform
        // scope only: a tenant's administrators neither see it nor edit, deactivate or delete it. The
        // tenant membership endpoints apply the same rule, so its membership and its roles inside the
        // tenant are managed from platform scope too.
        return Users().Where(account => !account.IsPlatform && memberUserIds.Contains(account.Id));
    }

    /// <inheritdoc />
    public async Task<User> CreateAsync(User user, string password)
    {
        user.PasswordHash = passwordHasher.HashPassword(password);
        dbContext.Users.Add(user);

        // A tenant is established for a request made from inside one, resolved to the platform for the
        // anonymous and self-service flows, and not established at all for the seeder, which runs
        // before any request. Only the first of those grants a membership, and asking whether a scope
        // exists before reading it is what keeps the other two working rather than failing.
        if (tenantContext.IsResolved && tenantContext.CurrentTenantId is { } activeTenantId)
        {
            // The account's key is generated when it is added rather than when it is saved, so the
            // membership can name it and both rows land in one transaction: an account is never left
            // behind without the membership that makes its creator able to see it.
            dbContext.TenantMemberships.Add(new() { TenantId = activeTenantId, UserId = user.Id });
        }

        await dbContext.SaveChangesAsync();
        return user;
    }

    public async Task UpdateAsync(User user)
    {
        // Never Users.Update(user): it marks every column modified, which writes back what the row held when it
        // was read and so undoes a password change made meanwhile. The change tracker knows what changed.
        var entry = dbContext.Entry(user);
        if (entry.State == EntityState.Detached)
        {
            throw new InvalidOperationException("An account is updated through the context it was loaded by.");
        }

        // The lockout columns are written in SQL alone (IAccountLockoutService), so that concurrent sign-ins
        // all count: a value set on the loaded row is not saved.
        entry.Property(u => u.AccessFailedCount).IsModified = false;
        entry.Property(u => u.LockoutEnd).IsModified = false;
        entry.Property(u => u.ConsecutiveLockouts).IsModified = false;
        await dbContext.SaveChangesAsync();
    }

    public async Task DeleteAsync(Guid id)
    {
        var user = await GetByIdAsync(id);
        if (user != null)
        {
            dbContext.Users.Remove(user);
            await dbContext.SaveChangesAsync();
        }
    }

    public async Task DeleteAsync(User user)
    {
        dbContext.Users.Remove(user);
        await dbContext.SaveChangesAsync();
    }

    public async Task<bool> ValidatePasswordAsync(User user, string password)
    {
        var isValid = passwordHasher.VerifyPassword(user.PasswordHash, password);
        if (isValid && passwordHasher.NeedsRehash(user.PasswordHash))
        {
            await UpgradeHashAsync(user, passwordHasher.HashPassword(password));
        }

        return isValid;
    }

    /// <summary>
    /// Stores the same password under a stronger hash. Written in SQL, past the audit log, because the password
    /// has not changed; and only over the hash just verified, so that it cannot undo a change of password
    /// made meanwhile.
    /// </summary>
    private async Task UpgradeHashAsync(User user, string upgradedHash)
    {
        var verifiedHash = user.PasswordHash;
        var upgraded = await dbContext.Users
            .Where(u => u.Id == user.Id && u.PasswordHash == verifiedHash)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.PasswordHash, upgradedHash));
        if (upgraded == 1)
        {
            // The loaded row follows, as already stored, so that a later save neither writes nor records it.
            var property = dbContext.Entry(user).Property(u => u.PasswordHash);
            property.OriginalValue = upgradedHash;
            property.CurrentValue = upgradedHash;
            property.IsModified = false;
        }
    }

    public async Task AssignRoleAsync(Guid userId, Guid roleId)
    {
        var userRole = new UserRole { UserId = userId, RoleId = roleId };
        dbContext.UserRoles.Add(userRole);
        await dbContext.SaveChangesAsync();
    }

    /// <inheritdoc />
    public async Task<RoleReplacementOutcome> ReplacePlatformRolesAsync(Guid userId, IReadOnlyCollection<Guid> roleIds, IReadOnlyCollection<Guid> seenRoleIds, CancellationToken cancellationToken = default)
    {
        // Outside a transaction the lock would end with the statement and protect nothing.
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("An account's platform roles are replaced inside a transaction.");
        }

        var locked = await dbContext.Database
            .SqlQuery<Guid>($"""SELECT "Id" FROM identity."Users" WHERE "Id" = {userId} FOR NO KEY UPDATE""")
            .ToListAsync(cancellationToken);
        if (locked.Count == 0)
        {
            return RoleReplacementOutcome.AccountNotFound;
        }

        var requestedRoleIds = roleIds.ToHashSet();
        var platformRoleIds = await dbContext.Roles
            .AsNoTracking()
            .AcrossAllTenants()
            .Where(role => role.TenantId == null)
            .Select(role => role.Id)
            .ToListAsync(cancellationToken);
        if (!requestedRoleIds.IsSubsetOf(platformRoleIds))
        {
            return RoleReplacementOutcome.RoleNotFound;
        }

        var held = await dbContext.UserRoles
            .Where(assignment => assignment.UserId == userId && platformRoleIds.Contains(assignment.RoleId))
            .ToListAsync(cancellationToken);
        var heldRoleIds = held.Select(assignment => assignment.RoleId).ToHashSet();
        if (!heldRoleIds.SetEquals(seenRoleIds))
        {
            return RoleReplacementOutcome.ChangedMeanwhile;
        }

        if (!heldRoleIds.SetEquals(requestedRoleIds))
        {
            dbContext.UserRoles.RemoveRange(held.Where(assignment => !requestedRoleIds.Contains(assignment.RoleId)));
            dbContext.UserRoles.AddRange(requestedRoleIds
                .Except(heldRoleIds)
                .Select(roleId => new UserRole { UserId = userId, RoleId = roleId }));
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        return RoleReplacementOutcome.Applied;
    }

    public async Task<bool> IsInRoleAsync(Guid userId, Guid roleId)
    {
        return await dbContext.UserRoles.AnyAsync(ur => ur.UserId == userId && ur.RoleId == roleId);
    }

    public async Task<User> UpdatePasswordAsync(User user, string password)
    {
        user.PasswordHash = passwordHasher.HashPassword(password);
        user.SecurityStamp = Guid.NewGuid();
        await UpdateAsync(user);
        return user;
    }

    public async Task UpdateLastSigninAsync(Guid userId)
    {
        await dbContext.Users
            .Where(u => u.Id == userId)
            .ExecuteUpdateAsync(set => set.SetProperty(u => u.LastSigninAt, DateTime.UtcNow));
    }
}
