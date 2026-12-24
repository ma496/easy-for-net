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
/// must be <c>AsNoTracking()</c> and lift the soft-delete filter.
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

    internal AuditSave(AppDbContext dbContext) => DbContext = dbContext;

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
    /// The entry of one record, added as an update when this save has none.
    /// </summary>
    /// <param name="id">The record's identifier.</param>
    public AuditDraft EntryFor<TEntity>(Guid id)
    {
        var entityId = id.ToString();
        var draft = _drafts.Find(candidate => candidate.EntityType == typeof(TEntity).Name
                                              && candidate.EntityId == entityId);
        if (draft is null)
        {
            draft = new AuditDraft(null, AuditAction.Updated, typeof(TEntity).Name, entityId);
            _drafts.Add(draft);
        }

        return draft;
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

    /// <summary>The record's readable name; cut to its column when the entry is written.</summary>
    public string? EntityName { get; set; }

    /// <summary>What the entry records.</summary>
    public List<AuditFieldChange> Fields { get; } = [];
}
