using System.Collections.Concurrent;
using Backend.Exceptions;
using Backend.Features.Identity.Core.Sessions;

namespace Backend.Tests.Fakes;

/// <summary>
/// Which sessions and accounts the test host's session store should behave as if it could not reach its
/// backing store for. It is a singleton, and a test names only sessions and accounts it created itself,
/// so a store that is "down" for one test is up for every other one running beside it.
/// </summary>
public sealed class SessionStoreFaults
{
    private readonly ConcurrentDictionary<string, byte> _unreachableSessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _undeletableSessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Func<CancellationToken, Task>> _beforeGet = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, byte> _unwritableUsers = new();
    private readonly ConcurrentDictionary<Guid, byte> _unrevocable = new();
    private readonly ConcurrentDictionary<Guid, Func<SessionRecord, Task>> _afterCreate = new();
    private readonly ConcurrentDictionary<Guid, Func<SessionRecord, Task>> _beforeReplace = new();

    /// <summary>Makes every read and delete of one session fail as an outage.</summary>
    /// <param name="sessionId">The session to make unreachable.</param>
    public void MakeUnreachable(string sessionId) => _unreachableSessions[sessionId] = 0;

    /// <summary>
    /// Makes every delete of one session fail as an outage while it can still be read: a store lost after the
    /// request was authenticated.
    /// </summary>
    /// <param name="sessionId">The session that cannot be deleted.</param>
    public void MakeUndeletable(string sessionId) => _undeletableSessions[sessionId] = 0;

    /// <summary>
    /// Ends the outage <see cref="MakeUnreachable"/> or <see cref="MakeUndeletable"/> started for one session.
    /// </summary>
    /// <param name="sessionId">The session that can be reached again.</param>
    public void MakeReachable(string sessionId)
    {
        _unreachableSessions.TryRemove(sessionId, out _);
        _undeletableSessions.TryRemove(sessionId, out _);
    }

    /// <summary>Runs something the next time one session is read, which authenticating a request does.</summary>
    /// <param name="sessionId">The session whose next read is waited for.</param>
    /// <param name="action">What to run, given the token the read was made with.</param>
    public void BeforeNextGet(string sessionId, Func<CancellationToken, Task> action) => _beforeGet[sessionId] = action;

    /// <summary>Makes every attempt to create or rewrite a session of one account fail as an outage.</summary>
    /// <param name="userId">The account whose new sessions cannot be stored.</param>
    public void MakeUnwritable(Guid userId) => _unwritableUsers[userId] = 0;

    /// <summary>Ends the outage <see cref="MakeUnwritable"/> started for one account.</summary>
    /// <param name="userId">The account whose sessions can be stored again.</param>
    public void MakeWritable(Guid userId) => _unwritableUsers.TryRemove(userId, out _);

    /// <summary>Makes every attempt to end all the sessions of one account or tenant fail as an outage.</summary>
    /// <param name="id">The account or tenant whose sessions cannot be ended.</param>
    public void MakeUnrevocable(Guid id) => _unrevocable[id] = 0;

    /// <summary>Ends the outage <see cref="MakeUnrevocable"/> started for one account or tenant.</summary>
    /// <param name="id">The account or tenant whose sessions can be ended again.</param>
    public void MakeRevocable(Guid id) => _unrevocable.TryRemove(id, out _);

    /// <summary>
    /// Runs something the next time a session of one account is stored, before whoever stored it carries on: what
    /// another request does in the middle of a sign-in.
    /// </summary>
    /// <param name="userId">The account whose next session is waited for.</param>
    /// <param name="action">What to run, given the session just stored.</param>
    public void AfterNextCreate(Guid userId, Func<SessionRecord, Task> action) => _afterCreate[userId] = action;

    /// <summary>
    /// Runs something the next time a session of one account is about to be rewritten: what another request does
    /// in the middle of a password change.
    /// </summary>
    /// <param name="userId">The account whose next rewrite is waited for.</param>
    /// <param name="action">What to run, given the session about to be written.</param>
    public void BeforeNextReplace(Guid userId, Func<SessionRecord, Task> action) => _beforeReplace[userId] = action;

    internal bool IsUnreachable(string sessionId) => _unreachableSessions.ContainsKey(sessionId);

    internal bool IsUndeletable(string sessionId) => IsUnreachable(sessionId) || _undeletableSessions.ContainsKey(sessionId);

    internal Task BeforeGetAsync(string sessionId, CancellationToken cancellationToken)
        => _beforeGet.TryRemove(sessionId, out var action) ? action(cancellationToken) : Task.CompletedTask;

    internal bool IsUnwritable(Guid userId) => _unwritableUsers.ContainsKey(userId);

    internal bool IsUnrevocable(Guid id) => _unrevocable.ContainsKey(id);

    internal Task AfterCreateAsync(SessionRecord session)
        => _afterCreate.TryRemove(session.UserId, out var action) ? action(session) : Task.CompletedTask;

    internal Task BeforeReplaceAsync(SessionRecord session)
        => _beforeReplace.TryRemove(session.UserId, out var action) ? action(session) : Task.CompletedTask;
}

/// <summary>
/// Wraps the real (in-memory) store of the test host and throws
/// <see cref="SessionStoreUnavailableException"/> - exactly what the Redis store throws when Redis is
/// down - for the sessions and accounts <see cref="SessionStoreFaults"/> names, passing everything else
/// straight through.
/// </summary>
/// <param name="inner">The store the host would have used.</param>
/// <param name="faults">What to fail for.</param>
public sealed class FaultInjectingSessionStore(ISessionStore inner, SessionStoreFaults faults) : ISessionStore
{
    /// <summary>Gets the store being wrapped.</summary>
    public ISessionStore Inner => inner;

    /// <inheritdoc />
    public async Task CreateAsync(SessionRecord session, CancellationToken cancellationToken = default)
    {
        if (faults.IsUnwritable(session.UserId))
        {
            throw Outage();
        }

        await inner.CreateAsync(session, cancellationToken);
        await faults.AfterCreateAsync(session);
    }

    /// <inheritdoc />
    public async Task ReplaceAsync(SessionRecord session, CancellationToken cancellationToken = default)
    {
        if (faults.IsUnwritable(session.UserId))
        {
            throw Outage();
        }

        await faults.BeforeReplaceAsync(session);
        await inner.ReplaceAsync(session, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<SessionRecord?> GetAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        await faults.BeforeGetAsync(sessionId, cancellationToken);
        return faults.IsUnreachable(sessionId) ? throw Outage() : await inner.GetAsync(sessionId, cancellationToken);
    }

    /// <inheritdoc />
    public Task DeleteAsync(string sessionId, CancellationToken cancellationToken = default)
        => faults.IsUndeletable(sessionId) ? throw Outage() : inner.DeleteAsync(sessionId, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> RevokeByUserAsync(Guid userId, CancellationToken cancellationToken = default)
        => faults.IsUnrevocable(userId) ? throw Outage() : inner.RevokeByUserAsync(userId, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> RevokeByUserExceptAsync(Guid userId, string keptSessionId, CancellationToken cancellationToken = default)
        => faults.IsUnrevocable(userId) ? throw Outage() : inner.RevokeByUserExceptAsync(userId, keptSessionId, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> RevokeByUserInTenantAsync(Guid userId, Guid? tenantId, CancellationToken cancellationToken = default)
        => faults.IsUnrevocable(userId) || (tenantId is { } id && faults.IsUnrevocable(id)) ? throw Outage() : inner.RevokeByUserInTenantAsync(userId, tenantId, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> RevokeByTenantAsync(Guid tenantId, CancellationToken cancellationToken = default)
        => faults.IsUnrevocable(tenantId) ? throw Outage() : inner.RevokeByTenantAsync(tenantId, cancellationToken);

    private static SessionStoreUnavailableException Outage()
        => new("The session store could not be reached (injected by the test host).");
}
