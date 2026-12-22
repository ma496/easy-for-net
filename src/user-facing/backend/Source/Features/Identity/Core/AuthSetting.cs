namespace Backend.Features.Identity.Core;

/// <summary>
/// Strongly-typed configuration options for the authentication subsystem, including token lifetimes and JWT settings.
/// </summary>
public class AuthSetting
{
    public JwtSetting Jwt { get; set; } = null!;
    public int AccessTokenValidity { get; set; } // in minutes
    public int RefreshTokenValidity { get; set; } // in hours

    /// <summary>
    /// When repeated wrong passwords lock an account out of sign-in, and for how long
    /// (<c>Auth:Lockout:*</c>). Every figure has a default, so the section may be left out.
    /// </summary>
    public LockoutSetting Lockout { get; set; } = new();
}

/// <summary>
/// The account lockout figures: after <see cref="Threshold"/> wrong passwords in a row the account is
/// locked out of sign-in, the first time for <see cref="FirstBackoffMinutes"/>, each further lockout in a
/// row for twice the one before, never longer than <see cref="MaxBackoffMinutes"/>.
/// </summary>
/// <remarks>
/// Whole minutes: a back-off shorter than a minute would hardly slow a guesser, and the per-IP
/// <c>auth-strict</c> limit already covers the seconds scale.
/// </remarks>
public class LockoutSetting
{
    /// <summary>The configuration key of <see cref="Threshold"/>.</summary>
    public const string ThresholdKey = "Auth:Lockout:Threshold";

    /// <summary>Attempts that lock the account. At least 1.</summary>
    /// <remarks>
    /// <b>Testing.</b> Under <c>Testing</c> a threshold configuration does not set is effectively no lockout
    /// (<see cref="int.MaxValue"/>), on purpose: every attempt is counted before its password is verified,
    /// so concurrent correct sign-ins past the threshold lock an account briefly, and a test suite signs in
    /// as its seeded accounts hundreds of times in parallel - held at the production figure it would trip
    /// the lockout and report it as unrelated tests failing with 429. The default lives here rather than
    /// in <c>appsettings.Testing.json</c> because that file is not in source control - it is written per
    /// machine and per generated project - so a default set there would not be inherited by anybody. The
    /// lockout tests run on a host that sets the figure.
    /// </remarks>
    public int Threshold { get; set; } = 5;

    /// <summary>The first lockout's length, in minutes. At least 1.</summary>
    public int FirstBackoffMinutes { get; set; } = 1;

    /// <summary>The longest a lockout lasts, in minutes. At least <see cref="FirstBackoffMinutes"/>.</summary>
    public int MaxBackoffMinutes { get; set; } = 15;

    /// <summary>
    /// How long a lockout lasts when <paramref name="previousLockouts"/> lockouts came before it in a row:
    /// the first back-off doubled once for each of them, capped at the maximum.
    /// </summary>
    /// <param name="previousLockouts">Lockouts in a row before this one; 0 for the first.</param>
    /// <returns>The lockout's length.</returns>
    public TimeSpan BackoffFor(int previousLockouts)
    {
        // Past 2^30 the product has long passed any sane cap, so the exponent stops there rather than overflow.
        var minutes = Math.Min(MaxBackoffMinutes, FirstBackoffMinutes * Math.Pow(2, Math.Clamp(previousLockouts, 0, 30)));
        return TimeSpan.FromMinutes(minutes);
    }
}

/// <summary>
/// JWT signing configuration: secret key, issuer, and audience used to validate issued access tokens.
/// </summary>
public class JwtSetting
{
    /// <summary>The signing key appsettings.json ships with; startup refuses it outside Development and Testing.</summary>
    public const string PlaceholderKey = "a long secret string used to sign jwts. usually set via matching environment variable.";
    /// <summary>The issuer appsettings.json ships with; startup refuses it outside Development and Testing.</summary>
    public const string PlaceholderIssuer = "the issuer of the jwt";
    /// <summary>The audience appsettings.json ships with; startup refuses it outside Development and Testing.</summary>
    public const string PlaceholderAudience = "the audience of the jwt";

    public string Key { get; set; } = null!;
    public string Issuer { get; set; } = null!;
    public string Audience { get; set; } = null!;
}
