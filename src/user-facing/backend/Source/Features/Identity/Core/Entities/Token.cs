using Backend.ShareData.Entities.Base;

namespace Backend.Features.Identity.Core.Entities;

/// <summary>
/// A short-lived, single-use token (e.g., email-verification or password-reset) issued to a <see cref="User"/>.
/// </summary>
[NotAudited("Single-use account tokens. What they are used for is the event, not the token.")]
public class Token : AuditableEntity<Guid>
{
    public string Value { get; set; } = null!;
    public DateTime Expiry { get; set; }
    public bool IsUsed { get; set; }
    public TokenPurpose Purpose { get; set; }

    /// <summary>
    /// What the token was issued for, when its purpose binds it to one: for
    /// <see cref="TokenPurpose.EmailChange"/>, the normalized address the confirmation link was mailed to,
    /// which must still be the account's pending address when the token is redeemed. <c>null</c> otherwise.
    /// </summary>
    public string? Target { get; set; }

    public Guid UserId { get; set; }
    public User User { get; set; } = null!;
}
