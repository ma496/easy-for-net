namespace Backend.Features.Identity.Core.Sessions;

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
