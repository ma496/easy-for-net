using System.Runtime.CompilerServices;
using System.Security.Claims;
using Backend.Features.Audit.Core.Entities;
using Backend.Features.Identity.Core;
using Backend.Features.Tenancy.Core;
using Backend.Processors;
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
/// It runs after the soft-delete, normalization and tenant rules of <see cref="AppDbContext"/>, so it sets
/// <see cref="AuditLog.TenantId"/> itself. That comes from the session's own claim and never from
/// <c>ITenantContext</c>, which code reopens for itself. <see cref="AuditSave.LogTenant"/> holds the rule.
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
/// <param name="accountNameLookup">Tells the platform's accounts from the rest.</param>
/// <param name="tenantMemberLookup">Tells the accounts that belong to the session's tenant.</param>
sealed class AuditInterceptor(IHttpContextAccessor httpContextAccessor,
                              IEnumerable<IAuditContributor> contributors,
                              IAccountNameLookup accountNameLookup,
                              ITenantMemberLookup tenantMemberLookup) : SaveChangesInterceptor
{
    private readonly IReadOnlyList<IAuditContributor> _contributors = contributors.ToList();

    /// <summary>The entries each context is saving right now.</summary>
    private readonly ConditionalWeakTable<DbContext, List<AuditLog>> _pending = new();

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
        => result - Release(eventData.Context);

    /// <inheritdoc />
    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(result - Release(eventData.Context));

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

        var save = new AuditSave(dbContext, SessionTenantId(httpContext));
        foreach (var row in dbContext.ChangeTracker.Entries()
                     .Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            if (AuditedKind.For(row.Metadata) is { } kind)
            {
                save.Add(kind.Read(row));
            }
        }

        if (save.Drafts.Count == 0)
        {
            return;
        }

        await save.PlaceAsync(accountNameLookup, tenantMemberLookup, cancellationToken);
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

        _pending.Add(dbContext, entries);
        dbContext.AuditLogs.AddRange(entries);
    }

    /// <summary>
    /// Stops tracking the entries a context was saving.
    /// </summary>
    /// <returns>How many there were, which the count a save answers with must leave out.</returns>
    private int Release(DbContext? context)
    {
        if (context is null || !_pending.TryGetValue(context, out var entries))
        {
            return 0;
        }

        _pending.Remove(context);
        foreach (var entry in entries)
        {
            context.Entry(entry).State = EntityState.Detached;
        }

        return entries.Count;
    }

    private static AuditLog ToEntry(AuditDraft draft, HttpContext httpContext, DateTime createdAt)
    {
        var actor = httpContext.User.Identity?.IsAuthenticated == true ? httpContext.User : null;
        var address = httpContext.Connection.RemoteIpAddress;

        return new AuditLog
        {
            TenantId = draft.TenantId,
            CreatedAt = createdAt,
            Action = draft.Action,
            EntityType = AuditText.ForColumn(draft.EntityType, AuditConstants.EntityTypeMaxLength),
            EntityId = AuditText.ForColumn(draft.EntityId, AuditConstants.EntityIdMaxLength),
            EntityName = AuditText.ForColumn(draft.EntityName, AuditConstants.EntityNameMaxLength),
            Changes = draft.Fields.Count > 0 ? new AuditChanges { Fields = draft.Fields }.ToJson() : null,
            ActorId = Guid.TryParse(actor?.FindFirstValue(ClaimTypes.NameIdentifier), out var actorId) ? actorId : null,
            ActorName = AuditText.ForColumn(actor?.FindFirstValue(ClaimTypes.Name), AuditConstants.ActorNameMaxLength),
            ActorIsPlatform = actor?.HasClaim(ClaimConstants.IsPlatform, bool.TrueString) == true,

            // The forwarded-headers middleware has already replaced a trusted proxy's address with the visitor's.
            IpAddress = AuditText.ForColumn(
                (address is { IsIPv4MappedToIPv6: true } ? address.MapToIPv4() : address)?.ToString(),
                AuditConstants.IpAddressMaxLength),
            UserAgent = AuditText.ForColumn(httpContext.Request.Headers.UserAgent.ToString(), AuditConstants.UserAgentMaxLength)
        };
    }

    private static Guid? SessionTenantId(HttpContext httpContext)
        => httpContext.User.Identity?.IsAuthenticated == true
            ? TenantContextProcessor.ReadSessionTenantId(httpContext.User)
            : null;
}
