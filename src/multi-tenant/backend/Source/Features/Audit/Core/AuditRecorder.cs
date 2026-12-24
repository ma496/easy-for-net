using Backend.Features.Audit.Core.Entities;
using Backend.Features.Tenancy.Core;

namespace Backend.Features.Audit.Core;

/// <summary>
/// Records security events, which <see cref="AuditInterceptor"/> cannot tell from an ordinary change or
/// does not see at all. Nothing is recorded outside a request.
/// </summary>
[AllowOutside]
public interface IAuditRecorder
{
    /// <summary>
    /// Names the change that is about to be saved: until the handle is disposed, the first save records
    /// <paramref name="action"/> in place of the record's ordinary <see cref="AuditAction.Created"/> or
    /// <see cref="AuditAction.Updated"/>, with the same fields. The entry is part of that save, so it is
    /// stored with the change or not at all. It is written even when no recorded value changed.
    /// Rolling the transaction back while the handle is open takes the entry with it and does not give the
    /// event to a later save: to try again, dispose the handle and begin the event anew.
    /// </summary>
    /// <param name="record">The <c>[Audited]</c> record the event is about, tracked by the request's context when it is saved.</param>
    /// <param name="action">The event.</param>
    /// <returns>A handle to dispose once the change is saved, so that no later save is taken for the event.</returns>
    IDisposable BeginEvent(object record, AuditAction action);

    /// <summary>
    /// Records an event that changes no record, on a context of its own. Call it once the outcome is
    /// settled, and never inside an open transaction: it would hold a second connection while the first
    /// waits for it. It takes no cancellation token, because what happened stays true when the client goes
    /// away, and it never throws: an entry that cannot be written is logged, and the request carries on.
    /// </summary>
    /// <param name="auditEvent">What happened.</param>
    Task RecordAsync(AuditEvent auditEvent);
}

/// <summary>Default <see cref="IAuditRecorder"/>.</summary>
/// <param name="dbContext">The request's context, whose next save <see cref="BeginEvent"/> names.</param>
/// <param name="eventScopes">Hands that name to the interceptor.</param>
/// <param name="scopeFactory">Gives each separate write a context of its own.</param>
/// <param name="httpContextAccessor">Finds the request being handled, if there is one.</param>
/// <param name="tenantMemberLookup">Tells whether an account belongs to the tenant that was named.</param>
/// <param name="logger">Told of an entry that could not be written.</param>
[NoDirectUse]
sealed class AuditRecorder(AppDbContext dbContext,
                           AuditEventScopes eventScopes,
                           IServiceScopeFactory scopeFactory,
                           IHttpContextAccessor httpContextAccessor,
                           ITenantMemberLookup tenantMemberLookup,
                           ILogger<AuditRecorder> logger) : IAuditRecorder
{
    /// <summary>The longest a request waits for an entry, a free connection included.</summary>
    private static readonly TimeSpan _writeTimeout = TimeSpan.FromSeconds(10);

    /// <inheritdoc />
    public IDisposable BeginEvent(object record, AuditAction action) => eventScopes.Begin(dbContext, record, action);

    /// <inheritdoc />
    public async Task RecordAsync(AuditEvent auditEvent)
    {
        if (httpContextAccessor.HttpContext is not { } httpContext)
        {
            return;
        }

        try
        {
            using var timeout = new CancellationTokenSource(_writeTimeout);
            await using var scope = scopeFactory.CreateAsyncScope();
            var ownContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            // The new scope's tenant is the log's, so the entry is attributed as any other row is.
            var logTenantId = await LogTenantAsync(ownContext, auditEvent, timeout.Token);
            var tenantContext = scope.ServiceProvider.GetRequiredService<ITenantContext>();
            using var tenantScope = logTenantId is { } tenantId
                ? tenantContext.BeginTenant(tenantId)
                : tenantContext.BeginPlatformScope();

            ownContext.AuditLogs.Add(ToEntry(auditEvent, httpContext));
            await ownContext.SaveChangesAsync(timeout.Token);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "The audit entry of a {Action} event could not be written.", auditEvent.Action);
        }
    }

    /// <summary>
    /// The log an event goes to. A platform account's is always the platform's.
    /// </summary>
    private async Task<Guid?> LogTenantAsync(AppDbContext ownContext, AuditEvent auditEvent, CancellationToken cancellationToken)
    {
        var tenantId = auditEvent.SessionTenantId;
        // No identifier holds a NUL, which PostgreSQL refuses: one sent on purpose must not keep the entry out.
        if (!auditEvent.IsByAccount && !string.IsNullOrWhiteSpace(auditEvent.NamedTenant) && !auditEvent.NamedTenant.Contains('\0'))
        {
            // Asked for a platform account and for nobody's name too, so that the time a refused sign-in
            // takes does not tell them from a member's.
            tenantId = await tenantMemberLookup.FindTenantOfMemberAsync(
                ownContext, auditEvent.NamedTenant, auditEvent.Account?.Id ?? Guid.Empty, cancellationToken);
        }

        return auditEvent.Account is { IsPlatform: false } ? tenantId : null;
    }

    private static AuditLog ToEntry(AuditEvent auditEvent, HttpContext httpContext)
    {
        var entry = AuditRequest.NewEntry(httpContext, auditEvent.Action, DateTime.UtcNow);
        if (auditEvent.Reason is not null || auditEvent.Fields.Count > 0)
        {
            entry.Changes = new AuditChanges { Fields = [.. auditEvent.Fields], Reason = auditEvent.Reason }.ToJson();
        }

        if (auditEvent.Account is { } account)
        {
            entry.EntityType = AuditConstants.AccountEntityType;
            entry.EntityId = account.Id.ToString();
            entry.EntityName = AuditText.ForColumn(account.Username, AuditConstants.EntityNameMaxLength);
            if (auditEvent.IsByAccount)
            {
                entry.ActorId = account.Id;
                entry.ActorName = AuditText.ForColumn(account.Username, AuditConstants.ActorNameMaxLength);
                entry.ActorIsPlatform = account.IsPlatform;
            }
        }

        return entry;
    }
}
