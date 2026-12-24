using System.Runtime.CompilerServices;
using System.Security.Claims;
using Backend.Features.Audit.Core.Entities;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Backend.Features.Audit.Core;

/// <summary>
/// Writes an <see cref="AuditLog"/> entry for each audited record a request creates, updates or deletes,
/// as part of the very save that changes it, so the change and its entry are both stored or neither is.
/// </summary>
/// <remarks>
/// <para>
/// It is one singleton added to every <see cref="AppDbContext"/>, so it keeps nothing about a request in
/// itself. Only work done while an HTTP request is being handled is recorded: seeding and background jobs
/// have no <see cref="HttpContext"/>.
/// </para>
/// <para>
/// It runs after the soft-delete and normalization rules of <see cref="AppDbContext"/>, so it sees a soft
/// delete as an update and turns it back into a deletion.
/// </para>
/// <para>
/// The entries it adds are taken out of the change tracker as soon as the save ends, however it ends. A
/// handler that catches a failed save and saves again on the same context would otherwise write entries
/// for a change that never happened. A save repeated after <c>acceptAllChangesOnSuccess: false</c> would
/// write them twice.
/// </para>
/// </remarks>
/// <param name="httpContextAccessor">Finds the request being handled, if there is one.</param>
/// <param name="contributors">The slices that shape how their own kinds are recorded.</param>
/// <param name="eventScopes">Tells a save that is a security event from an ordinary change.</param>
sealed class AuditInterceptor(IHttpContextAccessor httpContextAccessor,
                              IEnumerable<IAuditContributor> contributors,
                              AuditEventScopes eventScopes) : SaveChangesInterceptor
{
    private readonly IReadOnlyList<IAuditContributor> _contributors = contributors.ToList();

    /// <summary>The entries each context is saving right now.</summary>
    private readonly ConditionalWeakTable<DbContext, PendingSave> _pending = new();

    /// <inheritdoc />
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        // Contributors are asynchronous only, and nothing in the application saves synchronously.
        RecordAsync(eventData.Context, CancellationToken.None).GetAwaiter().GetResult();
        return result;
    }

    /// <inheritdoc />
    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        await RecordAsync(eventData.Context, cancellationToken);
        return result;
    }

    /// <inheritdoc />
    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
        => result - Release(eventData.Context, saved: true);

    /// <inheritdoc />
    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(result - Release(eventData.Context, saved: true));

    /// <inheritdoc />
    public override void SaveChangesFailed(DbContextErrorEventData eventData) => Release(eventData.Context);

    /// <inheritdoc />
    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Release(eventData.Context);
        return Task.CompletedTask;
    }

    // EF reports a save that finds a row gone or changed here, and not to SaveChangesFailed.

    /// <inheritdoc />
    public override InterceptionResult ThrowingConcurrencyException(ConcurrencyExceptionEventData eventData, InterceptionResult result)
    {
        Release(eventData.Context);
        return result;
    }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult> ThrowingConcurrencyExceptionAsync(ConcurrencyExceptionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        Release(eventData.Context);
        return ValueTask.FromResult(result);
    }

    /// <inheritdoc />
    public override void SaveChangesCanceled(DbContextEventData eventData) => Release(eventData.Context);

    /// <inheritdoc />
    public override Task SaveChangesCanceledAsync(DbContextEventData eventData, CancellationToken cancellationToken = default)
    {
        Release(eventData.Context);
        return Task.CompletedTask;
    }

    private async Task RecordAsync(DbContext? context, CancellationToken cancellationToken)
    {
        if (context is not AppDbContext dbContext)
        {
            return;
        }

        // Entries of a save that stopped between this hook and the ones above, such as in another interceptor.
        Release(dbContext);

        if (httpContextAccessor.HttpContext is not { } httpContext)
        {
            return;
        }

        var save = new AuditSave(dbContext);
        foreach (var row in dbContext.ChangeTracker.Entries()
                     .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            if (AuditedKind.For(row.Metadata) is { } kind)
            {
                save.Add(kind.Read(row));
            }
        }

        var securityEvent = eventScopes.Pending(dbContext);
        if (securityEvent is not null)
        {
            save.Name(securityEvent);
        }

        if (save.Drafts.Count == 0)
        {
            return;
        }

        foreach (var contributor in _contributors)
        {
            await contributor.ContributeAsync(save, cancellationToken);
        }

        var createdAt = DateTime.UtcNow;
        var entries = save.Drafts
            .Where(draft => draft.Action != AuditAction.Updated || draft.Fields.Count > 0)
            .Select(draft => ToEntry(draft, httpContext, createdAt))
            .ToList();
        if (entries.Count == 0)
        {
            return;
        }

        _pending.Add(dbContext, new PendingSave(entries, securityEvent));
        if (securityEvent is not null)
        {
            securityEvent.IsRecorded = true;
        }

        dbContext.AuditLogs.AddRange(entries);
    }

    /// <summary>
    /// Stops tracking the entries a context was saving. An event among them that was not saved is left for
    /// the next save to record.
    /// </summary>
    /// <returns>How many there were, which the count a save answers with must leave out.</returns>
    private int Release(DbContext? context, bool saved = false)
    {
        if (context is null || !_pending.TryGetValue(context, out var pending))
        {
            return 0;
        }

        _pending.Remove(context);
        foreach (var entry in pending.Entries)
        {
            context.Entry(entry).State = EntityState.Detached;
        }

        if (!saved && pending.Event is { } securityEvent)
        {
            securityEvent.IsRecorded = false;
        }

        return pending.Entries.Count;
    }

    private static AuditLog ToEntry(AuditDraft draft, HttpContext httpContext, DateTime createdAt)
    {
        var actor = httpContext.User.Identity?.IsAuthenticated == true ? httpContext.User : null;
        var entry = AuditRequest.NewEntry(httpContext, draft.Action, createdAt);

        entry.EntityType = AuditText.ForColumn(draft.EntityType, AuditConstants.EntityTypeMaxLength);
        entry.EntityId = AuditText.ForColumn(draft.EntityId, AuditConstants.EntityIdMaxLength);
        entry.EntityName = AuditText.ForColumn(draft.EntityName, AuditConstants.EntityNameMaxLength);
        entry.Changes = draft.Fields.Count > 0 ? new AuditChanges { Fields = draft.Fields }.ToJson() : null;
        entry.ActorId = Guid.TryParse(actor?.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId) ? actorId : null;
        entry.ActorName = AuditText.ForColumn(actor?.FindFirstValue(ClaimTypes.Name), AuditConstants.ActorNameMaxLength);

        return entry;
    }

    /// <summary>What one save is writing.</summary>
    private sealed record PendingSave(List<AuditLog> Entries, AuditEventScope? Event);
}
