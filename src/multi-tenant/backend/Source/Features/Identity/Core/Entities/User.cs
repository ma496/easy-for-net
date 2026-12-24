using Backend.ShareData.Entities.Base;

namespace Backend.Features.Identity.Core.Entities;

/// <summary>
/// Represents an authenticated principal in the system, holding identity, credentials, profile data, and role memberships.
/// </summary>
[Audited(nameof(Username), Account = nameof(Id))]
public class User : AuditableEntity<Guid>, IHasNormalizedProperties, ISystemCreated
{
    public bool SystemCreated { get; set; }
    public string Username { get; set; } = null!;
    [AuditIgnored]
    public string UsernameNormalized { get; private set; } = null!;
    public string Email { get; set; } = null!;
    [AuditIgnored]
    public string EmailNormalized { get; private set; } = null!;

    /// <summary>
    /// The address the account asked to change its email to, waiting for confirmation through a
    /// <see cref="TokenPurpose.EmailChange"/> token sent there. It reserves nothing: the address is
    /// checked against other accounts' <see cref="Email"/> when it is requested and again when it is
    /// confirmed. <c>null</c> when no change is pending.
    /// </summary>
    public string? PendingEmail { get; set; }
    [AuditIgnored]
    public string? PendingEmailNormalized { get; private set; }
    [AuditHidden]
    public string PasswordHash { get; set; } = null!;
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Whether the account belongs to the platform tier. It names the tier the account works in and
    /// nothing it may do - what it may do is decided, as for every account, by the roles it holds,
    /// narrowed to the scope it is acting in. An account created while acting in no tenant is a
    /// platform account; one created inside a tenant, or by self-service sign-up, is not.
    /// </summary>
    public bool IsPlatform { get; set; }
    public bool IsEmailVerified { get; set; }
    [AuditIgnored]
    public DateTime? LastSigninAt { get; set; }
    public string? Image { get; set; }

    /// <summary>
    /// Rotated whenever the account's credentials change (password change or reset) and when it is
    /// deactivated. Every refresh-token row records the stamp its chain was signed in under, and a renewal
    /// whose row names an older stamp is refused. Existing rows default to <see cref="Guid.Empty"/>.
    /// </summary>
    [AuditIgnored]
    public Guid SecurityStamp { get; set; }

    /// <summary>
    /// Wrong passwords given for the account since its last successful sign-in or its last lockout,
    /// whichever came later. Reaching the configured threshold locks the account and resets the count
    /// to 0. Incremented in SQL, never read-modify-write, so concurrent failures all count.
    /// </summary>
    [AuditIgnored]
    public int AccessFailedCount { get; set; }

    /// <summary>
    /// The UTC time a lockout ends. While it is in the future, sign-in is refused before the password
    /// is checked. <c>null</c>, or a time in the past, when the account is not locked out.
    /// </summary>
    [AuditIgnored]
    public DateTime? LockoutEnd { get; set; }

    /// <summary>
    /// Lockouts in a row since the last successful sign-in or password reset. The next lockout's
    /// back-off doubles with each one (capped), which is why it is kept apart from
    /// <see cref="AccessFailedCount"/>, reset at every lockout.
    /// </summary>
    [AuditIgnored]
    public int ConsecutiveLockouts { get; set; }

    public ICollection<UserRole> UserRoles { get; set; } = [];
    public ICollection<AuthToken> AuthTokens { get; set; } = [];
    public ICollection<Token> Tokens { get; set; } = [];

    public void NormalizeProperties()
    {
        UsernameNormalized = Username.Trim().ToLowerInvariant();
        EmailNormalized = Email.Trim().ToLowerInvariant();
        PendingEmailNormalized = PendingEmail?.Trim().ToLowerInvariant();
    }
}