using Backend.Features.Identity.Core;
using Backend.Features.Tenancy.Core;
using Backend.ShareData.Entities.Base;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Backend.Features.Audit.Core;

/// <summary>
/// Lets a slice shape how its own <c>[Audited]</c> kinds are recorded, where the plain column-by-column
/// entry says too little or too much: a join row folded into its owner by name, a JSON column expanded.
/// </summary>
/// <remarks>
/// Implementations are discovered by reflection and registered as singletons, so they hold no state and
/// inject no scoped service. A name is read with one query for the whole save, never one per entry, and
/// through <see cref="AuditSave.DbContext"/>, so that it sees the transaction in progress. The change
/// tracker is asked first, because a record created by the same save is not in the database yet. A query
/// must be <c>AsNoTracking()</c> and lift the query filters.
/// </remarks>
[AllowOutside]
public interface IAuditContributor
{
    /// <summary>
    /// Adjusts the entries about to be written with one save. Called once for a save that changes at
    /// least one audited record.
    /// </summary>
    /// <param name="save">The save and its entries.</param>
    /// <param name="cancellationToken">Cancels the lookups, and the save with them.</param>
    Task ContributeAsync(AuditSave save, CancellationToken cancellationToken);
}

/// <summary>
/// One save being recorded: its context and the entries it is about to write.
/// </summary>
[AllowOutside]
public sealed class AuditSave
{
    private readonly List<AuditDraft> _drafts = [];
    private readonly Guid? _sessionTenantId;

    /// <summary>The accounts this save's entries are about, without the platform's own.</summary>
    private HashSet<Guid> _ordinaryAccounts = [];

    /// <summary>The ones of them that are members of the session's tenant.</summary>
    private IReadOnlySet<Guid> _members = new HashSet<Guid>();

    internal AuditSave(AppDbContext dbContext, Guid? sessionTenantId)
    {
        DbContext = dbContext;
        _sessionTenantId = sessionTenantId;
    }

    /// <summary>The context being saved.</summary>
    public AppDbContext DbContext { get; }

    internal IReadOnlyList<AuditDraft> Drafts => _drafts;

    /// <summary>The entries of one kind.</summary>
    public IReadOnlyList<AuditDraft> Of<TEntity>()
        => _drafts.Where(draft => draft.EntityType == typeof(TEntity).Name).ToList();

    /// <summary>Removes and returns the entries of one kind, which the caller records another way.</summary>
    public IReadOnlyList<AuditDraft> Take<TEntity>()
    {
        var taken = Of<TEntity>();
        _drafts.RemoveAll(taken.Contains);
        return taken;
    }

    /// <summary>
    /// The entry of one record in one log, added as an update when this save has none.
    /// The same record may have one entry in each of two tenants' logs.
    /// </summary>
    /// <param name="id">The record's identifier.</param>
    /// <param name="logTenantId">The log the change belongs to, as <see cref="LogTenant"/> answers it.</param>
    public AuditDraft EntryFor<TEntity>(Guid id, Guid? logTenantId)
    {
        var entityId = id.ToString();
        var draft = _drafts.Find(candidate => candidate.EntityType == typeof(TEntity).Name
                                              && candidate.EntityId == entityId
                                              && candidate.TenantId == logTenantId);
        if (draft is null)
        {
            draft = new AuditDraft(null, AuditAction.Updated, typeof(TEntity).Name, entityId) { TenantId = logTenantId };
            _drafts.Add(draft);
        }

        return draft;
    }

    /// <summary>
    /// The log a change belongs to: the platform's (<see langword="null"/>) for a session acting in no
    /// tenant and for a request with no session, else the changed record's own tenant, else the
    /// session's. A tenant's member endpoints can change another tenant the caller administers.
    /// </summary>
    /// <remarks>
    /// A change about an account is held to more, because a tenant's log must not identify an account that
    /// is none of the tenant's business. One about a platform account is always in the platform's log, even
    /// when the record names a tenant, as its membership does. One about an account that names no tenant
    /// itself, such as its profile, is in the session's tenant only when the account is a member there: an
    /// anonymous endpoint may change any account while carrying somebody else's session.
    /// </remarks>
    /// <param name="recordTenantId">The changed record's tenant, if it names one.</param>
    /// <param name="accountId">
    /// The account the change is about, if it is about one. It must be the
    /// <see cref="AuditedAttribute.Account"/> of a row in this save; any other goes to the platform's log.
    /// </param>
    public Guid? LogTenant(Guid? recordTenantId, Guid? accountId = null)
    {
        if (_sessionTenantId is null)
        {
            return null;
        }

        if (accountId is not { } account)
        {
            return recordTenantId ?? _sessionTenantId;
        }

        return _ordinaryAccounts.Contains(account)
            ? recordTenantId ?? (_members.Contains(account) ? _sessionTenantId : null)
            : null;
    }

    /// <summary>
    /// Decides the log of every entry read from a row. The standing of all the accounts they are about is
    /// read with at most two queries, and with none for a session acting in no tenant.
    /// </summary>
    /// <param name="accountNameLookup">Tells the platform's accounts from the rest.</param>
    /// <param name="tenantMemberLookup">Tells the accounts that belong to a tenant.</param>
    /// <param name="namedTenant">
    /// For a request with no session, the identifier of the tenant its address names. A security event goes
    /// to that tenant's log when its account is an ordinary member there; other changes never do.
    /// </param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    internal async Task PlaceAsync(IAccountNameLookup accountNameLookup, ITenantMemberLookup tenantMemberLookup, string? namedTenant, CancellationToken cancellationToken)
    {
        var accountIds = _drafts.Select(draft => draft.AccountId).OfType<Guid>().ToHashSet();
        if (_sessionTenantId is { } tenantId && accountIds.Count > 0)
        {
            var accounts = await accountNameLookup.FindAsync(DbContext, accountIds, cancellationToken);
            _ordinaryAccounts = accountIds.Where(id => accounts.GetValueOrDefault(id) is not { IsPlatform: true }).ToHashSet();
            _members = await tenantMemberLookup.FindMembersAsync(DbContext, tenantId, accountIds, cancellationToken);
        }

        foreach (var draft in _drafts)
        {
            draft.TenantId = LogTenant(draft.RecordTenantId, draft.AccountId);
        }

        if (namedTenant is not null
            && _drafts.Find(draft => draft.IsEvent) is { AccountId: { } accountId } securityEvent
            && (await accountNameLookup.FindAsync(DbContext, [accountId], cancellationToken)).GetValueOrDefault(accountId) is { IsPlatform: false })
        {
            securityEvent.TenantId = await tenantMemberLookup.FindTenantOfMemberAsync(DbContext, namedTenant, accountId, cancellationToken);
        }
    }

    internal void Add(AuditDraft draft) => _drafts.Add(draft);

    /// <summary>
    /// Makes the entry of the record an event is about say so, reading the record when this save does not
    /// change it.
    /// </summary>
    internal void Name(AuditEventScope scope)
    {
        var draft = _drafts.Find(candidate => ReferenceEquals(candidate.Row?.Entity, scope.Record));
        if (draft is null)
        {
            var row = DbContext.Entry(scope.Record);
            var kind = AuditedKind.For(row.Metadata)
                       ?? throw new InvalidOperationException($"{row.Metadata.ClrType.Name} is not [Audited], so no event can be recorded about it.");
            draft = kind.Read(row);
            Add(draft);
        }

        draft.Action = scope.Action;
        draft.IsEvent = true;
    }
}

/// <summary>
/// An entry before it is written. An update left with no <see cref="Fields"/> is not written at all.
/// </summary>
[AllowOutside]
public sealed class AuditDraft
{
    internal AuditDraft(EntityEntry? row, AuditAction action, string entityType, string? entityId)
    {
        Row = row;
        Action = action;
        EntityType = entityType;
        EntityId = entityId;
    }

    /// <summary>The changed row, or <see langword="null"/> for an entry a contributor added.</summary>
    public EntityEntry? Row { get; }

    /// <summary>What the entry says happened.</summary>
    public AuditAction Action { get; internal set; }

    public string EntityType { get; }
    public string? EntityId { get; }

    /// <summary>
    /// The tenant whose log it goes to, or <see langword="null"/> for the platform's. A contributor that
    /// changes it asks <see cref="AuditSave.LogTenant"/>.
    /// </summary>
    public Guid? TenantId { get; set; }

    /// <summary>Whether it records a security event, not an ordinary change.</summary>
    internal bool IsEvent { get; set; }

    /// <summary>The changed row's own tenant, if it names one.</summary>
    internal Guid? RecordTenantId { get; init; }

    /// <summary>The account the changed row is about, if it is about one.</summary>
    internal Guid? AccountId { get; init; }

    /// <summary>The record's readable name; cut to its column when the entry is written.</summary>
    public string? EntityName { get; set; }

    /// <summary>What the entry records.</summary>
    public List<AuditFieldChange> Fields { get; } = [];
}
