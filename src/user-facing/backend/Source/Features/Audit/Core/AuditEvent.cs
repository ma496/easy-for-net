namespace Backend.Features.Audit.Core;

/// <summary>
/// Something that happened to an account without changing a record: a sign-in, a refused one, a sign-out.
/// Recorded with <see cref="IAuditRecorder.RecordAsync"/>.
/// </summary>
[AllowOutside]
public sealed class AuditEvent
{
    private AuditEvent(AuditAction action, AuditAccount? account)
    {
        Action = action;
        Account = account;
    }

    /// <summary>What happened.</summary>
    public AuditAction Action { get; }

    /// <summary>The account it happened to, or <see langword="null"/> when nobody has the name that was given.</summary>
    public AuditAccount? Account { get; }

    /// <summary>Whether the account itself did it, in a session of its own, and is the entry's actor.</summary>
    internal bool IsByAccount { get; private init; }

    /// <summary>Why it was refused.</summary>
    internal string? Reason { get; private init; }

    /// <summary>What else the entry says.</summary>
    internal IReadOnlyList<AuditFieldChange> Fields { get; private init; } = [];

    /// <summary>
    /// What an account did in a session of its own, the one it has just been given or has just ended.
    /// </summary>
    /// <param name="action">What it did.</param>
    /// <param name="account">The account.</param>
    /// <param name="fields">What else the entry says.</param>
    public static AuditEvent InSession(AuditAction action, AuditAccount account, params IReadOnlyList<AuditFieldChange> fields)
        => new(action, account) { IsByAccount = true, Fields = fields };

    /// <summary>
    /// What happened to an account while nobody had proven to be it. The entry names no actor.
    /// </summary>
    /// <param name="action">What happened.</param>
    /// <param name="account">
    /// The account, or <see langword="null"/> when the name given is nobody's. Say so with
    /// <paramref name="reason"/>, and never pass on what was typed: people type passwords into that field.
    /// </param>
    /// <param name="reason">Why it was refused, as a stable code and never a message.</param>
    public static AuditEvent WithoutSession(AuditAction action, AuditAccount? account, string? reason = null)
        => new(action, account) { Reason = reason };
}

/// <summary>The account an <see cref="AuditEvent"/> is about.</summary>
/// <param name="Id">The account.</param>
/// <param name="Username">Its username, as stored and never as typed.</param>
[AllowOutside]
public sealed record AuditAccount(Guid Id, string Username);
