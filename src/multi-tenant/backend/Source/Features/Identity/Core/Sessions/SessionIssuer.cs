using System.Security.Claims;
using System.Security.Cryptography;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Settings.Core;
using Backend.Features.Tenancy.Core;

namespace Backend.Features.Identity.Core.Sessions;

/// <summary>
/// Issues every session: at sign-in, when a sign-in ticket is redeemed, at a renewal and on tenant switch or exit.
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
    /// <exception cref="SessionStoreUnavailableException">
    /// The session store could not be reached. No new session is left. The replaced one is, when it is the one that
    /// could not be ended, though nothing can renew it any more.
    /// </exception>
    Task<IssuedSession> IssueAsync(User account, SessionScope scope, ReplacedSession? replaced = null, CancellationToken cancellationToken = default);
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
            httpContext.ThrowError(ErrorCodes.EmailNotVerified, StatusCodes.Status400BadRequest);
        }

        var session = await StoreSessionAsync(account, scope, cancellationToken);
        var claims = SessionClaims.ForToken(account.Id, session.SessionId);
        TokenPair tokens;
        bool current;
        try
        {
            await EndReplacedAsync(account.Id, replaced?.SessionId);
            tokens = CreateTokens(account.Id, claims);
            current = await StoreTokensAsync(session, tokens, scope.RecordedTenantId, replaced?.SecurityStamp ?? account.SecurityStamp);
        }
        catch
        {
            // The store may have failed to end the replaced session, an account deleted meanwhile refuses the row
            // after its sessions were swept, and a read that failed has confirmed nothing. Nobody was told of this
            // session, nor of a row left behind.
            await WithdrawAsync(session.SessionId);
            throw;
        }

        if (!current)
        {
            await WithdrawAsync(session.SessionId);
            httpContext.ThrowError(ErrorCodes.SessionAccessChanged, StatusCodes.Status401Unauthorized);
        }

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

    /// <summary>
    /// Reads what the account may do in the scope and stores a session that grants it.
    /// </summary>
    private async Task<SessionRecord> StoreSessionAsync(User user, SessionScope scope, CancellationToken cancellationToken)
    {
        var grants = await SessionGrants.ReadAsync(dbContext, permissionFeatureFilter, user.Id, scope.TenantId, user.IsPlatform, cancellationToken);

        var now = DateTimeOffset.UtcNow;
        var session = new SessionRecord
        {
            SessionId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)),
            UserId = user.Id,
            Username = user.Username,
            Email = user.Email,
            IsPlatform = user.IsPlatform,
            TenantId = scope.TenantId,
            TenantIdentifier = scope.TenantId is null ? null : scope.TenantIdentifier?.Trim().ToLowerInvariant(),
            Roles = grants.Roles,
            Permissions = grants.Permissions,
            SecurityStamp = user.SecurityStamp,
            CreatedAt = now,
            ExpiresAt = now.AddHours(authSetting.Value.RefreshTokenValidity),
        };

        await sessionStore.CreateAsync(session, cancellationToken);

        return session;
    }

    /// <summary>
    /// Whether a session still describes what its account may do: its tenant can still be acted in, under the same
    /// identifier, and its roles and permissions are the ones the account holds there now.
    /// </summary>
    private async Task<bool> IsCurrentAsync(SessionRecord session)
    {
        if (session.TenantId is { } tenantId
            && !string.Equals(await SessionGrants.UsableTenantIdentifierAsync(dbContext, session.UserId, tenantId, CancellationToken.None),
                              session.TenantIdentifier, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var grants = await SessionGrants.ReadAsync(dbContext, permissionFeatureFilter, session.UserId, session.TenantId, session.IsPlatform, CancellationToken.None);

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
    /// Ends the session being replaced, if there is one. Refresh rows first and the store record second, so
    /// nothing can renew it if the store fails in between.
    /// </summary>
    private async Task EndReplacedAsync(Guid userId, string? sessionId)
    {
        if (sessionId is null)
        {
            return;
        }

        await authTokenService.RevokeSessionAsync(userId, sessionId, CancellationToken.None);
        await sessionStore.DeleteAsync(sessionId, CancellationToken.None);
    }

    /// <summary>
    /// Stores the refresh row of a session just stored, and takes it back when the account's access has changed
    /// since the issuance was authorized.
    /// </summary>
    /// <returns><see langword="false"/> when it has, and the session must be withdrawn.</returns>
    private async Task<bool> StoreTokensAsync(SessionRecord session, TokenPair tokens, Guid? recordedTenantId, Guid authorizingStamp)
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
        if (currentStamp == authorizingStamp && await IsCurrentAsync(session))
        {
            return true;
        }

        await authTokenService.RevokeSessionAsync(session.UserId, session.SessionId, CancellationToken.None);
        return false;
    }

    /// <summary>
    /// Ends a session stored for an issuance now refused, by a stored job when the store fails.
    /// </summary>
    private Task WithdrawAsync(string sessionId)
        => sessionRevocationService.RevokeNowOrLaterAsync(service => service.EndSessionsAsync(new List<string> { sessionId }, CancellationToken.None));
}
