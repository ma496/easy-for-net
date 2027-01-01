namespace Backend.Features.Identity.Core.Sessions;

/// <summary>
/// Where a session acts.
/// </summary>
/// <param name="TenantId">The acting tenant, or <see langword="null"/> for none.</param>
/// <param name="TenantIdentifier">
/// The acting tenant's normalized identifier, from the read the caller authorized entering it with;
/// ignored when <paramref name="TenantId"/> is <see langword="null"/>.
/// </param>
public sealed record SessionScope(Guid? TenantId, string? TenantIdentifier)
{
    /// <summary>
    /// Gets the recorded tenant, which a later renewal tries to act in. Left out, it is the acting tenant; only
    /// a renewal, whose session may not act in the tenant it belongs to, has another to name.
    /// </summary>
    public Guid? RecordedTenantId { get; init; } = TenantId;
}

/// <summary>
/// The session an issuance replaces.
/// </summary>
/// <param name="SessionId">The session to end, or <see langword="null"/> when a refresh row named none.</param>
/// <param name="SecurityStamp">The account security stamp that authorized this issuance.</param>
public sealed record ReplacedSession(string? SessionId, Guid SecurityStamp);

/// <summary>
/// A session that stands, with the tokens that name it.
/// </summary>
/// <param name="Session">The stored session.</param>
/// <param name="Tokens">Its token pair.</param>
public sealed record IssuedSession(SessionRecord Session, TokenPair Tokens);

/// <summary>
/// An access token and the refresh token that renews it.
/// </summary>
/// <remarks>
/// FastEndpoints' <see cref="TokenResponse"/> cannot carry the two expiries here: nothing outside its assembly
/// can set them. It stays the JSON a client is answered with.
/// </remarks>
/// <param name="UserId">The account the pair belongs to.</param>
/// <param name="AccessToken">The signed access token.</param>
/// <param name="AccessExpiry">When the access token expires, in UTC.</param>
/// <param name="RefreshToken">The refresh token.</param>
/// <param name="RefreshExpiry">When the refresh token expires, in UTC.</param>
public sealed record TokenPair(Guid UserId, string AccessToken, DateTime AccessExpiry, string RefreshToken, DateTime RefreshExpiry)
{
    /// <summary>The pair as a client is answered with it.</summary>
    /// <returns>The response body.</returns>
    public TokenResponse ToResponse()
        => new() { UserId = UserId.ToString(), AccessToken = AccessToken, RefreshToken = RefreshToken };
}