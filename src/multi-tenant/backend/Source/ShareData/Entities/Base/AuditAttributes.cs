namespace Backend.ShareData.Entities.Base;

/// <summary>
/// Declares that creating, updating and deleting rows of this entity is recorded in the audit log.
/// Every persisted entity carries this or <see cref="NotAuditedAttribute"/>, and an architecture test
/// fails for one that carries neither. The entity's type name is the kind the log stores.
/// </summary>
/// <param name="nameProperties">
/// The properties whose values name a row in the log, given with <c>nameof</c>. Name every one it takes to
/// tell the row from others like it, the most readable first: an update records only what changed, so the
/// rest of the row is not in its entry. None, when no column of the entity reads as a name.
/// </param>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class AuditedAttribute(params string[] nameProperties) : Attribute
{
    /// <summary>
    /// The properties whose values name a row in the log, joined in this order. Empty when it has none.
    /// </summary>
    public IReadOnlyList<string> NameProperties { get; } = nameProperties;

    /// <summary>
    /// The property holding the account a row is about, given with <c>nameof</c>, or <see langword="null"/>
    /// when a row is about none. It decides which log may name the account: a tenant's log never identifies
    /// a platform account, nor an account that is not the tenant's own.
    /// </summary>
    public string? Account { get; set; }
}

/// <summary>
/// Declares that changes to this entity are deliberately left out of the audit log.
/// </summary>
/// <param name="reason">Why they are, so the decision stays on the record.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class NotAuditedAttribute(string reason) : Attribute
{
    /// <summary>
    /// Why changes to the entity are not recorded.
    /// </summary>
    public string Reason { get; } = reason;
}

/// <summary>
/// Marks a property of an <see cref="AuditedAttribute">audited</see> entity whose value must never reach
/// the audit log. The log says only that it changed.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
public sealed class AuditHiddenAttribute : Attribute
{
}

/// <summary>
/// Marks a property of an <see cref="AuditedAttribute">audited</see> entity that the audit log leaves
/// out altogether: bookkeeping such as a timestamp, a counter or a normalized copy. A change to
/// ignored properties alone is not recorded.
/// </summary>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
public sealed class AuditIgnoredAttribute : Attribute
{
}
