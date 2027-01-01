using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using System.Security.Cryptography;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Settings.Core;
using Backend.Features.Tenancy.Core;

namespace Backend.Features.Identity.Core.Sessions;

/// <summary>
/// Issues sessions. Sign-in and ticket redemption get a session with its token pair from the first method;
/// renewal and tenant switch or exit still go through the other two and <c>TokenService</c>.
/// </summary>
public interface ISessionIssuer
{
    /// <summary>
    /// Issues a session from start to finish: applies the email-verification rule of the scope, stores the
    /// session, ends the one it replaces, signs and stores the token pair, checks that the account's access has
    /// not changed meanwhile, and sets the auth and refresh-token cookies.
    /// </summary>
    /// <remarks>
    /// The caller has already proven the account and settled that it may act in the scope, and writes its own
    /// audit entry once this returns. A refusal is thrown as a <see cref="ValidationFailureException"/>, like any
    /// coded error, and sets no cookie: <see cref="ErrorCodes.EmailNotVerified"/> (400), which leaves everything as
    /// it was, or <see cref="ErrorCodes.SessionAccessChanged"/> (401), which leaves no new session and no replaced one.
    /// </remarks>
    /// <param name="account">The account the session belongs to, as it was read to prove it.</param>
    /// <param name="scope">Where the session acts.</param>
    /// <param name="replaced">
    /// The session this one replaces, and the security stamp that authorized replacing it. When left out, nothing
    /// is ended and the stamp is the account's own.
    /// </param>
    /// <param name="cancellationToken">
    /// Token used to cancel the issuance until its session is stored. Nothing after that is cancellable, so a
    /// caller going away leaves no half-issued session.
    /// </param>
    /// <returns>The stored session and its token pair.</returns>
    /// <exception cref="SessionStoreUnavailableException">The session store could not be reached.</exception>
    Task<IssuedSession> IssueAsync(User account, SessionScope scope, ReplacedSession? replaced = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates and stores a session for an account acting in one tenant, and issues no tokens for it.
    /// </summary>
    /// <param name="user">The account the session belongs to.</param>
    /// <param name="tenantId">The tenant the session acts in, or <see langword="null"/> for none.</param>
    /// <param name="tenantIdentifier">
    /// That tenant's normalized identifier, taken from the read the caller already made to authorize
    /// entering it; ignored when <paramref name="tenantId"/> is <see langword="null"/>.
    /// </param>
    /// <param name="cancellationToken">Token used to cancel the reads and the write.</param>
    /// <returns>The stored session.</returns>
    /// <exception cref="SessionStoreUnavailableException">The session could not be stored.</exception>
    Task<SessionRecord> IssueAsync(User user, Guid? tenantId, string? tenantIdentifier, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether a session just minted still describes what its account may do. Asked once the session and its
    /// refresh-token row are both stored: a change to the roles, permissions, plan, membership or tenant that committed before then may
    /// have ended the account's sessions before this one could be found, and one that commits afterwards finds it.
    /// </summary>
    /// <param name="session">The session just minted.</param>
    /// <param name="cancellationToken">Token used to cancel the reads.</param>
    /// <returns><see langword="false"/> when the session must be withdrawn.</returns>
    Task<bool> IsCurrentAsync(SessionRecord session, CancellationToken cancellationToken = default);
}

/// <summary>
/// Default <see cref="ISessionIssuer"/>. The grants are read exactly as a token used to be minted with
/// them - <see cref="SessionGrants.ReadAsync"/>, for the tenant being acted in and no other - and the
/// session lives for the refresh-token lifetime, the longest a session can be renewed for.
/// </summary>
[NoDirectUse]
public sealed class SessionIssuer(AppDbContext dbContext,
                                  IPermissionFeatureFilter permissionFeatureFilter,
                                  ISessionStore sessionStore,
                                  IAuthTokenService authTokenService,
                                  ISessionRevocationService sessionRevocationService,
                                  ISettingProvider settingProvider,
                                  IHttpContextAccessor httpContextAccessor,
                                  IOptions<AuthSetting> authSetting,
                                  TimeProvider? timeProvider = null) : ISessionIssuer
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task<IssuedSession> IssueAsync(User account, SessionScope scope, ReplacedSession? replaced = null, CancellationToken cancellationToken = default)
    {
        var httpContext = httpContextAccessor.HttpContext
                          ?? throw new InvalidOperationException("A session is issued only while a request is being answered.");

        // The setting of the tenant the session will act in - its own override, else the platform's - or the
        // platform's when it acts in none.
        var generalSettings = await settingProvider.GetAsync<GeneralSettings>(scope.TenantId, cancellationToken);
        if (generalSettings.IsEmailVerificationRequired && !account.IsEmailVerified)
        {
            Refuse(httpContext, ErrorCodes.EmailNotVerified, StatusCodes.Status400BadRequest);
        }

        var session = await IssueAsync(account, scope.TenantId, scope.TenantIdentifier, cancellationToken);

        // Refresh rows first and the store record second, so nothing can renew the session if the store fails in between.
        if (replaced?.SessionId is { } replacedSessionId)
        {
            await authTokenService.RevokeSessionAsync(account.Id, replacedSessionId, CancellationToken.None);
            await sessionStore.DeleteAsync(replacedSessionId, CancellationToken.None);
        }

        var claims = SessionClaims.ForToken(account.Id, session.SessionId);
        var tokens = CreateTokens(account.Id, claims);

        await StoreTokensAsync(httpContext, session, tokens, scope.RecordedTenantId, replaced?.SecurityStamp ?? account.SecurityStamp);

        // Only now does the session stand, so a refused issuance has set no cookie.
        await CookieAuth.SignInAsync(user => user.Claims.AddRange(claims));
        httpContext.Response.Cookies.Append(RefreshTokenCookie.Name, $"{tokens.UserId}:{tokens.RefreshToken}", new CookieOptions
        {
            HttpOnly = true,
            Secure = httpContext.Request.IsHttps,
            SameSite = SameSiteMode.Strict,
            Expires = tokens.RefreshExpiry
        });

        return new IssuedSession(session, tokens);
    }

    /// <inheritdoc />
    public async Task<SessionRecord> IssueAsync(User user, Guid? tenantId, string? tenantIdentifier, CancellationToken cancellationToken = default)
    {
        var grants = await SessionGrants.ReadAsync(dbContext, permissionFeatureFilter, user.Id, tenantId, user.IsPlatform, cancellationToken);

        var now = DateTimeOffset.UtcNow;
        var session = new SessionRecord
        {
            SessionId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)),
            UserId = user.Id,
            Username = user.Username,
            Email = user.Email,
            IsPlatform = user.IsPlatform,
            TenantId = tenantId,
            TenantIdentifier = tenantId is null ? null : tenantIdentifier?.Trim().ToLowerInvariant(),
            Roles = grants.Roles,
            Permissions = grants.Permissions,
            SecurityStamp = user.SecurityStamp,
            CreatedAt = now,
            ExpiresAt = now.AddHours(authSetting.Value.RefreshTokenValidity),
        };

        await sessionStore.CreateAsync(session, cancellationToken);

        return session;
    }

    /// <inheritdoc />
    public async Task<bool> IsCurrentAsync(SessionRecord session, CancellationToken cancellationToken = default)
    {
        if (session.TenantId is { } tenantId
            && !string.Equals(await SessionGrants.UsableTenantIdentifierAsync(dbContext, session.UserId, tenantId, cancellationToken),
                              session.TenantIdentifier, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var grants = await SessionGrants.ReadAsync(dbContext, permissionFeatureFilter, session.UserId, session.TenantId, session.IsPlatform, cancellationToken);

        return grants.Roles.ToHashSet(StringComparer.Ordinal).SetEquals(session.Roles)
               && grants.Permissions.ToHashSet(StringComparer.Ordinal).SetEquals(session.Permissions);
    }

    /// <summary>
    /// Signs the access token naming the session and generates the refresh token that renews it.
    /// </summary>
    private TokenPair CreateTokens(Guid userId, List<Claim> claims)
    {
        var setting = authSetting.Value;
        var now = _timeProvider.GetUtcNow();
        var accessExpiry = now.AddMinutes(setting.AccessTokenValidity).UtcDateTime;
        var accessToken = JwtBearer.CreateToken(options =>
        {
            options.SigningKey = setting.Jwt.Key;
            options.Issuer = setting.Jwt.Issuer;
            options.Audience = setting.Jwt.Audience;
            options.ExpireAt = accessExpiry;
            options.User.Claims.AddRange(claims);
        });

        return new TokenPair(
            userId,
            accessToken,
            accessExpiry,
            Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)),
            now.AddHours(setting.RefreshTokenValidity).UtcDateTime);
    }

    /// <summary>
    /// Stores the refresh row of a session just stored, and withdraws both when the account's access changed
    /// since the issuance was authorized or when that cannot be settled.
    /// </summary>
    private async Task StoreTokensAsync(HttpContext httpContext, SessionRecord session, TokenPair tokens, Guid? recordedTenantId, Guid authorizingStamp)
    {
        bool current;
        try
        {
            await authTokenService.SaveTokenAsync(tokens, recordedTenantId, session.SessionId, authorizingStamp);

            // The stamp and the grants are read again now that the row and the session both exist. A change that
            // committed after this issuance was authorized may have swept the account's rows and sessions before
            // these two were written. When both still match, the two were stored before any such change
            // committed, and the revocation that follows it reaches them.
            var currentStamp = await dbContext.Users
                .AsNoTracking()
                .Where(user => user.Id == session.UserId)
                .Select(user => (Guid?)user.SecurityStamp)
                .FirstOrDefaultAsync(CancellationToken.None);
            current = currentStamp == authorizingStamp && await IsCurrentAsync(session, CancellationToken.None);
            if (!current)
            {
                await authTokenService.RevokeSessionAsync(session.UserId, session.SessionId, CancellationToken.None);
            }
        }
        catch
        {
            // An account deleted meanwhile refuses the row after its sessions were swept, and a read that failed
            // has confirmed nothing. A row left behind was never handed to the client.
            await WithdrawAsync(session.SessionId);
            throw;
        }

        if (!current)
        {
            await WithdrawAsync(session.SessionId);
            Refuse(httpContext, ErrorCodes.SessionAccessChanged, StatusCodes.Status401Unauthorized);
        }
    }

    /// <summary>
    /// Ends a session stored for an issuance now refused, by a stored job when the store fails.
    /// </summary>
    private Task WithdrawAsync(string sessionId)
        => sessionRevocationService.RevokeNowOrLaterAsync(service => service.EndSessionsAsync(new List<string> { sessionId }, CancellationToken.None));

    /// <summary>
    /// Raises a coded error on the endpoint answering the request.
    /// </summary>
    [DoesNotReturn]
    private static void Refuse(HttpContext httpContext, ErrorCode code, int statusCode)
    {
        ValidationContext.Instance.AddError(httpContext.ResolveEnglishFallback(code), code.Value);
        ValidationContext.Instance.ThrowIfAnyErrors(statusCode);
        throw new UnreachableException("ThrowIfAnyErrors returned with an error recorded.");
    }
}