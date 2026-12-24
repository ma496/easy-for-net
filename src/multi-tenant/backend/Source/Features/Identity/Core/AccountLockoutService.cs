using System.Security.Cryptography;
using Backend.Features.Identity.Core.Entities;

namespace Backend.Features.Identity.Core;

/// <summary>
/// Locks an account out of password sign-in for a growing back-off after repeated wrong passwords, and
/// keeps an unknown account's refusal as costly as a known one's.
/// </summary>
/// <remarks>
/// Only <c>account/token</c> counts: a sign-in ticket proves a session already established, so it is
/// neither counted nor refused. The rule holds for every account, platform accounts included. A lockout
/// shows that the account exists (an unknown name is never locked), which the per-IP <c>auth-strict</c>
/// limit makes slow to exploit.
/// <para>
/// Every attempt is <b>reserved before the password is verified</b>: one atomic update adds it to the
/// count, only while the account is not locked out, and returns the count. An attempt past the threshold
/// is refused without verifying, so however many requests arrive at once, at most the threshold's worth
/// reach the hasher before the account is locked.
/// </para>
/// </remarks>
public interface IAccountLockoutService
{
    /// <summary>
    /// Reserves one sign-in attempt for the account: counts it, unless the account is locked out, and
    /// says whether its password may be verified.
    /// </summary>
    /// <param name="userId">The account signing in.</param>
    /// <param name="cancellationToken">Token used to cancel the writes.</param>
    /// <returns>
    /// The refusal, when the password may not be verified (the account is locked already, or this attempt is
    /// past the threshold and has just locked it); otherwise <see langword="null"/>, and the password is verified.
    /// </returns>
    Task<LockoutRefusal?> ReserveAttemptAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Records that a reserved attempt's password was wrong: when the attempts counted have reached the
    /// threshold, locks the account out for the next back-off and starts the count again. Applied once
    /// however many concurrent failures ask for it.
    /// </summary>
    /// <param name="userId">The account whose password was wrong.</param>
    /// <param name="cancellationToken">Token used to cancel the read before the lockout, which itself is not cancellable.</param>
    /// <returns>Whether this failure locked the account, which only one of several concurrent ones does.</returns>
    Task<bool> RecordFailureAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Clears the count, the lockout and the lockouts in a row, in SQL: after the right password, a
    /// password reset or a confirmed email change. Joins the caller's transaction, if one is open.
    /// </summary>
    /// <param name="userId">The account to clear.</param>
    /// <param name="cancellationToken">Token used to cancel the write.</param>
    Task ClearAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// What an unknown username or email costs in place of a known account's attempt: the same reserving
    /// update (matching no row), then <paramref name="password"/> verified against a fixed hash made by the
    /// same hasher and iterations as a real account's - so the refusal takes the time a wrong password does.
    /// </summary>
    /// <param name="password">The password the caller sent.</param>
    /// <param name="cancellationToken">Token used to cancel the write.</param>
    Task VerifyAgainstUnknownAccountAsync(string password, CancellationToken cancellationToken);
}

/// <summary>An attempt refused because the account is locked out.</summary>
/// <param name="Remaining">The time the account stays locked out.</param>
/// <param name="HasJustLocked">Whether this attempt is the one that locked it.</param>
public readonly record struct LockoutRefusal(TimeSpan Remaining, bool HasJustLocked);

/// <summary>
/// EF Core implementation of <see cref="IAccountLockoutService"/>, configured by <c>Auth:Lockout</c>.
/// </summary>
/// <remarks>
/// Every lockout condition is judged against the API's clock (<see cref="DateTime.UtcNow"/>, passed as a
/// parameter), never the database's, so the check and the <c>Retry-After</c> it answers agree.
/// </remarks>
[NoDirectUse]
public class AccountLockoutService(AppDbContext dbContext,
                                   IPasswordHasher passwordHasher,
                                   IOptions<AuthSetting> authSetting) : IAccountLockoutService
{
    // Hashed once per process, from a random password nobody knows. Made through the injected hasher so it
    // has exactly the iterations a fresh account's hash has; two first requests racing may each hash one,
    // and either result serves.
    private static string? _unknownAccountHash;

    private LockoutSetting Setting => authSetting.Value.Lockout;

    /// <inheritdoc />
    public async Task<LockoutRefusal?> ReserveAttemptAsync(Guid userId, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var reserved = await ReserveAsync(userId, now, cancellationToken);
        if (reserved is null)
        {
            // Locked out: nothing was counted, and the password is not looked at.
            return new LockoutRefusal(await RemainingAsync(userId, cancellationToken), HasJustLocked: false);
        }

        if (reserved.AccessFailedCount <= Setting.Threshold)
        {
            return null;
        }

        // Past the threshold: earlier attempts of this burst are still being verified, and enough of them
        // to reach the threshold may all be wrong. This one is not verified; it locks the account (once,
        // however many get here) and is refused like any attempt made during the lockout.
        // Concurrent correct sign-ins past the threshold are refused here too, and briefly lock the account
        // until one of the verified ones clears it: the accepted cost of never letting a burst reach the
        // hasher. Rarely the lockout is already gone when it is read below - a concurrent correct sign-in
        // cleared it, or it ended - and the attempt is still refused, with no time left, which goes out as
        // Retry-After: 1, so the caller simply tries again.
        // The read is not cancellable either, so that the caller always learns of the lockout it caused.
        var hasJustLocked = await ApplyLockoutAsync(userId, reserved.ConsecutiveLockouts, now);
        return new LockoutRefusal(await RemainingAsync(userId, CancellationToken.None), hasJustLocked);
    }

    /// <inheritdoc />
    public async Task<bool> RecordFailureAsync(Guid userId, CancellationToken cancellationToken)
    {
        // The failure was counted when the attempt was reserved; all that is left is the lockout, when the
        // count has reached the threshold. Re-read rather than taken from the reservation, since a
        // concurrent attempt may have locked the account and started the count again meanwhile.
        var state = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.AccessFailedCount, u.ConsecutiveLockouts })
            .SingleOrDefaultAsync(cancellationToken);
        return state is not null
               && state.AccessFailedCount >= Setting.Threshold
               && await ApplyLockoutAsync(userId, state.ConsecutiveLockouts, DateTime.UtcNow);
    }

    /// <inheritdoc />
    public async Task ClearAsync(Guid userId, CancellationToken cancellationToken)
    {
        await dbContext.Users
            .Where(u => u.Id == userId && (u.AccessFailedCount != 0 || u.LockoutEnd != null || u.ConsecutiveLockouts != 0))
            .ExecuteUpdateAsync(set => set
                .SetProperty(u => u.AccessFailedCount, 0)
                .SetProperty(u => u.LockoutEnd, (DateTime?)null)
                .SetProperty(u => u.ConsecutiveLockouts, 0), cancellationToken);
    }

    /// <inheritdoc />
    public async Task VerifyAgainstUnknownAccountAsync(string password, CancellationToken cancellationToken)
    {
        // No account has the empty key, so this counts nothing; it is the same statement a known account's
        // attempt runs, so both paths do one update before hashing.
        await ReserveAsync(Guid.Empty, DateTime.UtcNow, cancellationToken);

        var hash = LazyInitializer.EnsureInitialized(ref _unknownAccountHash,
            () => passwordHasher.HashPassword(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))));
        passwordHasher.VerifyPassword(hash, password);
    }

    /// <summary>
    /// Adds one to the account's count, only while it is not locked out, in one statement, and returns the
    /// count and the lockouts in a row as they stand after it; <see langword="null"/> when the account is
    /// locked out (or does not exist). Concurrent reservations queue on the row lock, so each sees a
    /// count of its own.
    /// </summary>
    private async Task<ReservedAttempt?> ReserveAsync(Guid userId, DateTime now, CancellationToken cancellationToken)
    {
        // Sent as written: a query that is not composed further is not wrapped, which an UPDATE ... RETURNING
        // could not be. The interpolated values are sent as parameters.
        var rows = await dbContext.Database
            .SqlQuery<ReservedAttempt>($"""
                UPDATE identity."Users"
                SET "AccessFailedCount" = "AccessFailedCount" + 1
                WHERE "Id" = {userId} AND ("LockoutEnd" IS NULL OR "LockoutEnd" <= {now})
                RETURNING "AccessFailedCount", "ConsecutiveLockouts"
                """)
            .ToListAsync(cancellationToken);
        return rows.Count == 0 ? null : rows[0];
    }

    /// <summary>
    /// Locks the account out for the back-off its lockouts in a row call for, adds one to them and starts
    /// the count again - only while it is not locked out, its count has reached the threshold and its
    /// lockouts in a row are still <paramref name="previousLockouts"/>, so once applied it matches nothing
    /// and concurrent callers apply it once. Not cancellable: a client that goes away could otherwise leave a
    /// lockout nobody knows took effect.
    /// </summary>
    /// <returns>Whether this call is the one that locked the account.</returns>
    private async Task<bool> ApplyLockoutAsync(Guid userId, int previousLockouts, DateTime now)
    {
        var threshold = Setting.Threshold;
        DateTime? lockoutEnd = now + Setting.BackoffFor(previousLockouts);
        var locked = await dbContext.Users
            .Where(u => u.Id == userId
                        && (u.LockoutEnd == null || u.LockoutEnd <= now)
                        && u.AccessFailedCount >= threshold
                        && u.ConsecutiveLockouts == previousLockouts)
            .ExecuteUpdateAsync(set => set
                .SetProperty(u => u.LockoutEnd, lockoutEnd)
                .SetProperty(u => u.ConsecutiveLockouts, previousLockouts + 1)
                .SetProperty(u => u.AccessFailedCount, 0), CancellationToken.None);
        return locked == 1;
    }

    /// <summary>How long the account stays locked out, never negative (a lockout ending meanwhile reads as zero).</summary>
    private async Task<TimeSpan> RemainingAsync(Guid userId, CancellationToken cancellationToken)
    {
        var lockoutEnd = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => u.LockoutEnd)
            .SingleOrDefaultAsync(cancellationToken);
        var remaining = (lockoutEnd ?? DateTime.UtcNow) - DateTime.UtcNow;
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    /// <summary>The row a reservation returns.</summary>
    private sealed class ReservedAttempt
    {
        public int AccessFailedCount { get; set; }
        public int ConsecutiveLockouts { get; set; }
    }
}
