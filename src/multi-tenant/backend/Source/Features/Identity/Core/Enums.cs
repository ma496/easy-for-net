namespace Backend.Features.Identity.Core;

/// <summary>
/// What a <see cref="Entities.Token"/> was issued for.
/// </summary>
public enum TokenPurpose
{
    EmailVerification,
    PasswordReset,
    EmailChange
}

/// <summary>
/// What became of replacing an account's roles in one scope inside a change already under way. Only
/// <see cref="Applied"/> wrote anything.
/// </summary>
[AllowOutside]
public enum RoleReplacementOutcome
{
    /// <summary>
    /// The account holds exactly the roles named.
    /// </summary>
    Applied,

    /// <summary>
    /// The account is not in the scope any more: not a member of the tenant, or deleted. The caller reports it
    /// as a missing account.
    /// </summary>
    AccountNotFound,

    /// <summary>
    /// A role named does not belong to the scope, or no longer does. The caller refuses its whole change with
    /// <see cref="ErrorCodes.ReferencedRecordNotFound"/>.
    /// </summary>
    RoleNotFound,

    /// <summary>
    /// The account's roles are not the ones the caller first saw. The caller refuses its whole change with
    /// <see cref="ErrorCodes.ConcurrentModification"/>.
    /// </summary>
    ChangedMeanwhile
}
