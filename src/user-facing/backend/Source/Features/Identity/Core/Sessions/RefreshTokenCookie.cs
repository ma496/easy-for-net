namespace Backend.Features.Identity.Core.Sessions;

/// <summary>
/// The cookie a browser client carries its refresh token in, as <c>UserId:RefreshToken</c>, so that the account
/// is known once the access token has expired.
/// </summary>
public static class RefreshTokenCookie
{
    /// <summary>The cookie's name.</summary>
    public const string Name = "refreshToken";

    /// <summary>Writes a token pair as the cookie's value.</summary>
    /// <param name="tokens">The pair whose refresh token the cookie carries.</param>
    /// <returns>The value, which <see cref="Parse"/> reads back.</returns>
    public static string Format(TokenPair tokens) => $"{tokens.UserId}:{tokens.RefreshToken}";

    /// <summary>Reads the cookie's value.</summary>
    /// <param name="value">The value a browser sent.</param>
    /// <returns>
    /// The account and the refresh token, either of them possibly empty. A value in any other form is taken whole
    /// as the refresh token, with <see langword="null"/> for the account it does not name.
    /// </returns>
    public static (string? UserId, string RefreshToken) Parse(string value)
    {
        var parts = value.Split(':');

        return parts.Length == 2 ? (parts[0], parts[1]) : (null, value);
    }
}
