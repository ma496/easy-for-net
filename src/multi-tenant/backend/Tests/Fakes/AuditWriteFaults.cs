using System.Collections.Concurrent;
using Backend.Features.Audit.Core;
using Backend.Features.Audit.Core.Entities;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Backend.Tests.Fakes;

/// <summary>
/// Fails or observes the writing of audit entries about the accounts a test names, all of which it created
/// itself, so that no test running beside it notices.
/// </summary>
/// <remarks>Registered after the host's own interceptors, so it sees the entries they add to a save.</remarks>
public sealed class AuditWriteFaults : SaveChangesInterceptor
{
    private readonly ConcurrentDictionary<string, int> _failed = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string EntityId, AuditAction Action), Action> _before = new();

    /// <summary>Makes every save holding an entry about one account fail.</summary>
    public void FailFor(Guid userId) => _failed[userId.ToString()] = 0;

    /// <summary>Ends what <see cref="FailFor"/> started, and says how many saves it failed.</summary>
    public int Recover(Guid userId) => _failed.TryRemove(userId.ToString(), out var count) ? count : 0;

    /// <summary>Runs something just before the next entry of one action about one account is written.</summary>
    public void BeforeNext(Guid userId, AuditAction action, Action run) => _before[(userId.ToString(), action)] = run;

    /// <inheritdoc />
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        foreach (var entry in eventData.Context!.ChangeTracker.Entries<AuditLog>().Select(row => row.Entity).Where(entry => entry.EntityId is not null))
        {
            if (_before.TryRemove((entry.EntityId!, entry.Action), out var run))
            {
                run();
            }

            if (_failed.TryGetValue(entry.EntityId!, out var count))
            {
                _failed[entry.EntityId!] = count + 1;
                throw new InvalidOperationException("The audit log cannot be written.");
            }
        }

        return ValueTask.FromResult(result);
    }
}
