using System.Runtime.CompilerServices;

namespace Backend.Features.Audit.Core;

/// <summary>
/// The event each context's next save is, from <see cref="IAuditRecorder.BeginEvent"/> to the singleton
/// <see cref="AuditInterceptor"/>.
/// </summary>
sealed class AuditEventScopes
{
    private readonly ConditionalWeakTable<DbContext, AuditEventScope> _open = new();

    /// <summary>Opens the event of one context. A context has one at a time.</summary>
    public AuditEventScope Begin(DbContext context, object record, AuditAction action)
    {
        var scope = new AuditEventScope(record, action, closed => Close(context, closed));
        _open.Add(context, scope);
        return scope;
    }

    /// <summary>The event the context's next save is, unless there is none or a save has recorded it.</summary>
    public AuditEventScope? Pending(DbContext context)
        => _open.TryGetValue(context, out var scope) && !scope.IsRecorded ? scope : null;

    /// <summary>Closes that event alone: one disposed twice must not close the event opened after it.</summary>
    private void Close(DbContext context, AuditEventScope closed)
    {
        if (_open.TryGetValue(context, out var scope) && ReferenceEquals(scope, closed))
        {
            _open.Remove(context);
        }
    }
}

/// <summary>One open event.</summary>
/// <param name="record">The record it is about.</param>
/// <param name="action">What it is.</param>
/// <param name="close">Closes it.</param>
sealed class AuditEventScope(object record, AuditAction action, Action<AuditEventScope> close) : IDisposable
{
    public object Record { get; } = record;
    public AuditAction Action { get; } = action;

    /// <summary>Whether a save holds its entry. One that fails gives it back to the next.</summary>
    public bool IsRecorded { get; set; }

    public void Dispose() => close(this);
}
