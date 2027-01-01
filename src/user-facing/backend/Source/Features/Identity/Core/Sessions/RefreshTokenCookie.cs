namespace Backend.Features.Identity.Core.Sessions;

/// <summary>
/// The cookie a browser client carries its refresh token in, as <c>UserId:RefreshToken</c>, so that the account
/// is known once the access token has expired.
/// </summary>
public static class RefreshTokenCookie
{
    /// <summary>The cookie's name.</summary>
    public const string Name = "refreshToken";
}
