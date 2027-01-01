using Backend.Attributes;
using Backend.Features.Identity.Core.Entities;

namespace Backend.Features.Identity.Core;

/// <summary>
/// Defines CRUD and lookup operations for <see cref="User"/> entities, including password management and role assignment.
/// </summary>
public interface IUserService
{
    Task<User?> GetByIdAsync(Guid id);
    Task<User?> GetByUsernameAsync(string username);
    Task<User?> GetByEmailAsync(string email);

    /// <summary>
    /// Every user account. Lists, searches and counts all narrow from this one query.
    /// </summary>
    /// <returns>A composable query over every account.</returns>
    IQueryable<User> Users();

    /// <summary>
    /// Creates an account with the supplied password.
    /// </summary>
    /// <param name="user">The account to create, carrying any role assignments it is to start with.</param>
    /// <param name="password">The initial password, hashed before it is stored.</param>
    /// <returns>The created account.</returns>
    Task<User> CreateAsync(User user, string password);

    /// <summary>
    /// Saves what was changed on a loaded account, and nothing else: a column the caller left alone is not
    /// written, so a change somebody else made to it since the account was read survives. The lockout columns
    /// are never written from here.
    /// </summary>
    /// <param name="user">The account, as loaded by this unit of work and then changed.</param>
    /// <exception cref="InvalidOperationException">The account was not loaded by this unit of work, so what changed on it is unknown.</exception>
    Task UpdateAsync(User user);

    /// <summary>
    /// Has the next save stamp a loaded account as updated, for a change that writes none of its columns, such as
    /// one to its roles.
    /// </summary>
    /// <param name="user">The account, as loaded by this unit of work.</param>
    void MarkUpdated(User user);

    /// <summary>
    /// Locks the account's row until the transaction in progress ends, so that changes decided by reading the
    /// account and then writing it happen one at a time, and answers with its active state as stored then. Anything
    /// else read before the lock may have changed while waiting for it: read again what the decision rests on.
    /// </summary>
    /// <param name="id">The account to lock.</param>
    /// <param name="cancellationToken">Token used to cancel the statement.</param>
    /// <returns>Whether the account is active, or <see langword="null"/> when it does not exist, or no longer does.</returns>
    /// <exception cref="InvalidOperationException">No transaction is open, so the lock would protect nothing.</exception>
    Task<bool?> LockAndReadActiveStateAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// The roles an account holds, read from the database as they stand now.
    /// </summary>
    /// <param name="userId">The account whose assignments are read.</param>
    /// <param name="cancellationToken">Token used to cancel the read.</param>
    /// <returns>The identifiers of the roles, deleted ones left out.</returns>
    Task<List<Guid>> GetRoleIdsAsync(Guid userId, CancellationToken cancellationToken = default);
    Task DeleteAsync(Guid id);
    Task DeleteAsync(User user);
    Task<bool> ValidatePasswordAsync(User user, string password);

    Task AssignRoleAsync(Guid userId, Guid roleId);
    Task<bool> IsInRoleAsync(Guid userId, Guid roleId);
    Task<User> UpdatePasswordAsync(User user, string password);
    Task UpdateLastSigninAsync(Guid userId);
}

/// <summary>
/// EF Core-backed implementation of <see cref="IUserService"/> that manages users, their passwords, and role memberships.
/// </summary>
[NoDirectUse]
public class UserService(AppDbContext dbContext,
                         IPasswordHasher passwordHasher) : IUserService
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
    public async Task<User> CreateAsync(User user, string password)
    {
        user.PasswordHash = passwordHasher.HashPassword(password);
        dbContext.Users.Add(user);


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

    /// <inheritdoc />
    public void MarkUpdated(User user)
    {
        // Both, because the save writes a column only when it is marked or its value differs from the one read, and
        // the account may have been stamped by somebody else since.
        var entry = dbContext.Entry(user);
        entry.Property(u => u.UpdatedAt).IsModified = true;
        entry.Property(u => u.UpdatedBy).IsModified = true;
    }

    /// <inheritdoc />
    public async Task<bool?> LockAndReadActiveStateAsync(Guid id, CancellationToken cancellationToken = default)
    {
        // Outside a transaction the lock would end with the statement and protect nothing.
        if (dbContext.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("An account is locked inside a transaction.");
        }

        // Not FOR UPDATE, which would also hold up every insert of a row that refers to the account, such as a
        // sign-in's token.
        var states = await dbContext.Database
            .SqlQuery<bool>($"""SELECT "IsActive" FROM identity."Users" WHERE "Id" = {id} FOR NO KEY UPDATE""")
            .ToListAsync(cancellationToken);
        return states.Count == 0 ? null : states[0];
    }

    /// <inheritdoc />
    public Task<List<Guid>> GetRoleIdsAsync(Guid userId, CancellationToken cancellationToken = default)
        => dbContext.Roles
            .AsNoTracking()
            .Where(role => role.UserRoles.Any(assignment => assignment.UserId == userId))
            .Select(role => role.Id)
            .ToListAsync(cancellationToken);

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
