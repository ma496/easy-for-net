using System.Linq.Expressions;
using Backend.Attributes;
using Hangfire;

namespace Backend.Features.Identity.Core.Sessions;

/// <summary>
/// Ends live sessions when something they were minted from has changed: the account, its password, the
/// roles it holds or what those roles grant. Each call deletes the matching sessions from the session
/// store, so their access tokens answer 401 on the very next request, together with the refresh-token
/// rows that belong to them, so none of them can be renewed either.
/// </summary>
/// <remarks>
/// <para>
/// This is the one contract another feature may name to end a session; nothing outside this feature
/// touches <see cref="ISessionStore"/> or the refresh-token rows directly. Every member speaks in
/// <see cref="Guid"/> and <see cref="string"/>, so no type of this feature leaks through it.
/// </para>
/// <para>
/// Revocation must run after the change it answers has committed: a change that rolls back must leave
/// every session working. It is refused with <see cref="InvalidOperationException"/> while a transaction
/// is open on the request's context, rather than joining it and deleting refresh rows that a rollback
/// would restore while the sessions they belong to stay deleted.
/// </para>
/// <para>
/// Every member can be stored as a background job (<see cref="RevokeNowOrLaterAsync"/>), so the retry policy
/// here is those jobs': it keeps trying for over two hours, longer than a session left behind lasts under the
/// default <c>Auth:AccessTokenValidity</c>. A direct call is not retried.
/// </para>
/// </remarks>
[AllowOutside]
[AutomaticRetry(Attempts = 30, DelaysInSeconds = [15, 30, 60, 120, 300])]
public interface ISessionRevocationService
{
    /// <summary>Ends every session of one account.</summary>
    /// <param name="userId">The account whose sessions are ended.</param>
    /// <param name="cancellationToken">Token used to cancel the deletes.</param>
    Task RevokeUserAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Ends every session of several accounts.</summary>
    /// <param name="userIds">The accounts whose sessions are ended.</param>
    /// <param name="cancellationToken">Token used to cancel the deletes.</param>
    Task RevokeUsersAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs one of the other members for a change that has already committed. When it fails, as it does while the
    /// session store cannot be reached, the same call is stored as a background job that ends the sessions once it
    /// can, and this returns instead of throwing; only a job that cannot be stored either surfaces. An endpoint
    /// revokes through this, because most changes cannot be repeated to end what an outage left: a deletion, or
    /// roles and permissions that are already saved.
    /// </summary>
    /// <param name="revocation">
    /// One call of a member of this service. Its arguments are stored with the job, so pass
    /// <see cref="CancellationToken.None"/>: the caller going away must not leave the old access in force.
    /// </param>
    /// <remarks>
    /// The job ends whatever the call matches when it runs, so a session signed in to or renewed between the store
    /// coming back and the job's next attempt ends with the rest, and its holder signs in again.
    /// </remarks>
    Task RevokeNowOrLaterAsync(Expression<Func<ISessionRevocationService, Task>> revocation);

    /// <summary>
    /// Ends sessions by their identifiers. It is the job the other members store for sessions whose refresh-token
    /// rows they had deleted when the session store failed. A retried call finds only the sessions still stored, and
    /// one the store deleted without its answer arriving has yet to be announced as ended, which this does.
    /// </summary>
    /// <param name="sessionIds">The sessions to end.</param>
    /// <param name="cancellationToken">Token used to cancel the deletes.</param>
    Task EndSessionsAsync(IReadOnlyCollection<string> sessionIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ends every session of everybody who holds a role. Changing what a role grants, or deleting it, ends
    /// sessions through this.
    /// </summary>
    /// <param name="roleId">The role, live or deleted: a deleted role keeps its assignments, so its holders are found.</param>
    /// <param name="cancellationToken">Token used to cancel the reads and the deletes.</param>
    /// <remarks>
    /// The holders are read when this runs, so an account given the role while the change was being made is among
    /// them, and a stored job ends the sessions of whoever holds the role by then.
    /// </remarks>
    Task RevokeRoleHoldersAsync(Guid roleId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ends every session of one account except one - the session a caller changing its own password is
    /// making the change from.
    /// </summary>
    /// <param name="userId">The account whose other sessions are ended.</param>
    /// <param name="keptSessionId">The session that survives.</param>
    /// <param name="cancellationToken">Token used to cancel the reads and the deletes.</param>
    Task RevokeUserExceptAsync(Guid userId, string keptSessionId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Default <see cref="ISessionRevocationService"/>. Refresh-token rows are deleted before the sessions, so
/// a session store outage part-way through still leaves nothing able to renew what was revoked.
/// </summary>
[NoDirectUse]
public sealed class SessionRevocationService(AppDbContext dbContext,
                                             ISessionStore sessionStore,
                                             ILogger<SessionRevocationService> logger) : ISessionRevocationService
{
    /// <inheritdoc />
    public Task RevokeUserAsync(Guid userId, CancellationToken cancellationToken = default)
        => RevokeUsersAsync([userId], cancellationToken);

    /// <inheritdoc />
    public async Task RevokeUsersAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default)
    {
        EnsureNoOpenTransaction();

        var accounts = userIds.Distinct().ToList();
        if (accounts.Count == 0)
        {
            return;
        }

        await dbContext.AuthTokens.Where(row => accounts.Contains(row.UserId)).ExecuteDeleteAsync(cancellationToken);
        foreach (var userId in accounts)
        {
            await sessionStore.RevokeByUserAsync(userId, cancellationToken);
        }
    }

    /// <inheritdoc />
    public async Task RevokeNowOrLaterAsync(Expression<Func<ISessionRevocationService, Task>> revocation)
    {
        // Checked before the try, so that calling this too early is an error rather than one more failure to retry.
        EnsureNoOpenTransaction();

        try
        {
            await revocation.Compile(preferInterpretation: true)(this);
        }
        catch (Exception exception)
        {
            // Logged first, so that this failure is on record even when the job cannot be stored either.
            logger.LogWarning(exception, "Sessions could not be ended now; storing a background job to end them.");
            BackgroundJob.Enqueue(revocation);
        }
    }

    /// <inheritdoc />
    public async Task EndSessionsAsync(IReadOnlyCollection<string> sessionIds, CancellationToken cancellationToken = default)
    {
        foreach (var sessionId in sessionIds.Distinct(StringComparer.Ordinal))
        {
            await sessionStore.DeleteAsync(sessionId, cancellationToken);
        }
    }

    /// <inheritdoc />
    public async Task RevokeRoleHoldersAsync(Guid roleId, CancellationToken cancellationToken = default)
    {
        EnsureNoOpenTransaction();

        // Asked of the assignments alone, never through the role, whose filter would hide a deleted one's.
        var holderIds = await dbContext.UserRoles
            .AsNoTracking()
            .Where(userRole => userRole.RoleId == roleId)
            .Select(userRole => userRole.UserId)
            .ToListAsync(cancellationToken);

        await RevokeUsersAsync(holderIds, cancellationToken);
    }

    /// <inheritdoc />
    public async Task RevokeUserExceptAsync(Guid userId, string keptSessionId, CancellationToken cancellationToken = default)
    {
        EnsureNoOpenTransaction();

        // A row naming no session predates the column and is revoked with the rest: it is not the kept one.
        var others = dbContext.AuthTokens.Where(row => row.UserId == userId && (row.SessionId == null || row.SessionId != keptSessionId));
        var sessionIds = await others
            .Where(row => row.SessionId != null)
            .Select(row => row.SessionId!)
            .ToListAsync(cancellationToken);

        try
        {
            await others.ExecuteDeleteAsync(cancellationToken);
            await EndSessionsAsync(sessionIds, cancellationToken);

            // The store's own index of the account reaches a session whose row is already gone.
            await sessionStore.RevokeByUserExceptAsync(userId, keptSessionId, cancellationToken);
        }
        catch
        {
            EndLater(sessionIds);
            throw;
        }
    }

    /// <summary>
    /// Stores a job that ends, by their identifiers, sessions whose refresh-token rows are already deleted: see
    /// <see cref="ISessionRevocationService.EndSessionsAsync"/> for what a retry of the call would miss.
    /// </summary>
    private static void EndLater(List<string> sessionIds)
    {
        if (sessionIds.Count > 0)
        {
            BackgroundJob.Enqueue<ISessionRevocationService>(service => service.EndSessionsAsync(sessionIds, CancellationToken.None));
        }
    }

    private void EnsureNoOpenTransaction()
    {
        if (dbContext.Database.CurrentTransaction is not null)
        {
            throw new InvalidOperationException(
                "Sessions are revoked after the change that ends them has committed, so that a rollback revokes nothing. Commit the transaction first.");
        }
    }
}
