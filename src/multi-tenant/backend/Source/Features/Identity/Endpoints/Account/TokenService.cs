using Backend.Features.Tenancy.Core;
using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Core.Sessions;
using Backend.Features.Settings.Core;
using Backend.Middleware;
using Microsoft.Extensions.Options;
using System.Security.Claims;

namespace Backend.Features.Identity.Endpoints.Account;

/// <summary>
/// FastEndpoints refresh-token service that issues and validates access/refresh token
/// pairs for the account sign-in flow, persisting tokens and synchronizing the auth
/// and refresh-token cookies on each issuance.
/// </summary>
/// <remarks>
/// The tenant a session acts in travels with the token pair rather than with the claims of the
/// session being replaced: it is recorded on the refresh-token row when the session is established
/// or switched, read back when that row is consumed, and written forward onto the row issued in its
/// place. A refresh therefore re-establishes the very tenant the session already had - it can
/// neither lose it as the session is renewed nor resurrect the one the user acted in before
/// switching - and the session minted for it is built for that tenant from the membership and role
/// assignments as they stand at that moment. The pair carries only the account and that session's
/// identifier; the roles and permissions live in the session store.
/// </remarks>
public class TokenService : RefreshTokenService<FastEndpoints.Security.TokenRequest, TokenResponse>
{
    /// <summary>
    /// Key under which the tenant of the session being issued is carried across the three steps of one
    /// issuance - validating the refresh request, building the claims, and persisting the new pair - because
    /// the framework hands those steps nothing but the user identifier.
    /// </summary>
    private const string SessionTenantItemKey = "Backend.Features.Identity.SessionTenant";

    /// <summary>
    /// Name of the cookie a browser client carries its refresh token in, as <c>UserId:RefreshToken</c>.
    /// It is named here once because three places read or write it: the issuance that sets it, the
    /// pre-processor that recovers a refresh request from it, and the tenant switch that revokes the
    /// pair it names before issuing the one that replaces it.
    /// </summary>
    public const string RefreshTokenCookieName = RefreshTokenCookie.Name;

    /// <summary>
    /// Key under which the claims built for a renewal are carried, so that the cookie principal is re-signed
    /// with exactly the claims the new access token carries.
    /// </summary>
    private const string CurrentClaimsItemKey = "CurrentClaims";

    /// <summary>
    /// Key under which the session-store record minted for the pair being issued is carried across the
    /// steps of one issuance, so the refresh-token row written for it names that session and what it grants is checked
    /// again once both are stored.
    /// </summary>
    private const string SessionItemKey = "Backend.Features.Identity.Session";

    /// <summary>
    /// Key under which the account's security stamp the pair being issued was authorized under is carried
    /// to the row written for it: the stamp read with the password at sign-in, off the consumed row at a
    /// refresh, with the account at a tenant switch or exit.
    /// </summary>
    private const string SecurityStampItemKey = "Backend.Features.Identity.SecurityStamp";

    /// <summary>
    /// Key under which the session a refresh replaces is carried from validating the request, which is
    /// where the consumed row is read, to building the renewed session, which is where it is deleted.
    /// </summary>
    private const string ReplacedSessionIdItemKey = "Backend.Features.Identity.ReplacedSessionId";

    private readonly IUserService _userService;
    private readonly IAuthTokenService _authTokenService;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly AppDbContext _dbContext;
    private readonly ISettingProvider _settingProvider;
    private readonly ISessionIssuer _sessionIssuer;
    private readonly ISessionStore _sessionStore;
    private readonly ISessionRevocationService _sessionRevocationService;
    private readonly int _refreshTokenValidity;

    /// <summary>
    /// Configures the underlying refresh-token pipeline using the supplied auth settings
    /// and registers a pre-processor that recovers the refresh token from the user's cookie.
    /// </summary>
    public TokenService(IUserService userService,
                       IOptions<AuthSetting> authSetting,
                       ISettingProvider settingProvider,
                       IAuthTokenService authTokenService,
                       IHttpContextAccessor httpContextAccessor,
                       AppDbContext dbContext,
                       ISessionIssuer sessionIssuer,
                       ISessionStore sessionStore,
                       ISessionRevocationService sessionRevocationService)
    {
        _userService = userService;
        var authSettingValue = authSetting.Value;
        _authTokenService = authTokenService;
        _httpContextAccessor = httpContextAccessor;
        _dbContext = dbContext;
        _sessionIssuer = sessionIssuer;
        _sessionStore = sessionStore;
        _sessionRevocationService = sessionRevocationService;
        _settingProvider = settingProvider;
        _refreshTokenValidity = authSettingValue.RefreshTokenValidity;

        Setup(o =>
        {
            o.TokenSigningKey = authSettingValue.Jwt.Key;
            o.Issuer = authSettingValue.Jwt.Issuer;
            o.Audience = authSettingValue.Jwt.Audience;
            o.AccessTokenValidity = TimeSpan.FromMinutes(authSettingValue.AccessTokenValidity);
            o.RefreshTokenValidity = TimeSpan.FromHours(authSettingValue.RefreshTokenValidity);

            o.Endpoint("account/refresh-token", ep =>
            {
                // Register the pre-processor to handle cookie-based tokens
                ep.PreProcessors(Order.Before, new RefreshTokenPreProcessor());
                // A refresh redeems a secret, so it is counted per address as sign-in is.
                ep.Options(x => x.RequireRateLimiting(RateLimitPolicies.AuthStrict));
            });
        });
    }

    /// <summary>
    /// Records, for the request being handled, the tenant the session about to be issued acts in, so that the
    /// refresh-token row written for it carries that tenant and every later refresh re-establishes the same
    /// one. Sign-in and tenant selection call this before asking for a token pair; a request that records
    /// nothing issues a session that acts in no tenant, which is the state a user with no active membership,
    /// or with several and no choice made between them, is in.
    /// </summary>
    /// <param name="httpContext">The request the session is being issued on.</param>
    /// <param name="tenantId">The tenant the session acts in, or <see langword="null"/> for none.</param>
    public static void RecordSessionTenant(HttpContext httpContext, Guid? tenantId)
        => httpContext.Items[SessionTenantItemKey] = tenantId;

    /// <summary>
    /// Records, for the request being handled, the session-store record the pair about to be issued belongs
    /// to and the account's security stamp it was authorized under, so the refresh-token row written for it
    /// names that session and carries that stamp. Every issuance point calls this after minting the session
    /// and before asking for the pair.
    /// </summary>
    /// <param name="httpContext">The request the pair is being issued on.</param>
    /// <param name="session">The session the pair belongs to, as <see cref="ISessionIssuer"/> returned it.</param>
    /// <param name="securityStamp">
    /// The account's <c>SecurityStamp</c> as it stood when the issuance was authorized - read together with
    /// the credentials or the row it was authorized on, never re-read afterwards.
    /// </param>
    public static void RecordSession(HttpContext httpContext, SessionRecord session, Guid securityStamp)
    {
        httpContext.Items[SessionItemKey] = session;
        httpContext.Items[SecurityStampItemKey] = securityStamp;
    }

    /// <summary>
    /// this method will be called whenever a new access/refresh token pair is being generated.
    /// store the tokens and expiry dates however you wish for the purpose of verifying
    /// future refresh requests.
    /// </summary>
    /// <param name="response"></param>
    /// <returns></returns>
    public override async Task PersistTokenAsync(TokenResponse response)
    {
        // The tenant is written onto the row alongside the tokens, because that row is all a later refresh
        // has to go on: the access token it renews has expired by then.
        if (ReadSecurityStamp() is not { } securityStamp || ReadSession() is not { } session)
            throw new InvalidOperationException("A token pair is issued only after its session and security stamp have been recorded.");

        bool current;
        try
        {
            var saved = await _authTokenService.SaveTokenAsync(response, ReadSessionTenant(), session.SessionId, securityStamp);

            // The stamp and what the session grants are read again now that the row and the session both exist. A
            // change that committed after this issuance was authorized - a password reset or a role taken away,
            // racing a refresh - may have swept the account's rows and sessions before these two were written, so
            // they are withdrawn and the issuance refused. When both still match, the two were stored before any
            // such change committed, and the revocation that follows it reaches them.
            var currentStamp = await _dbContext.Users
                .AsNoTracking()
                .Where(user => user.Id == saved.UserId)
                .Select(user => (Guid?)user.SecurityStamp)
                .FirstOrDefaultAsync();
            current = currentStamp == securityStamp && await _sessionIssuer.IsCurrentAsync(session);
            if (!current)
                await _authTokenService.RevokeRefreshTokenAsync(saved.UserId, response.RefreshToken);
        }
        catch
        {
            // The session is already stored and the cookie naming it already set. An account deleted since the
            // issuance was authorized refuses the row after its sessions were swept, and a read that failed has
            // confirmed nothing, so the session is withdrawn. A row left behind was never handed to the client,
            // and could only renew into a session read afresh.
            await WithdrawAsync(session.SessionId);
            throw;
        }

        if (!current)
        {
            await WithdrawAsync(session.SessionId);
            var code = ErrorCodes.SessionAccessChanged;

            // Raised on the endpoint answering the request, which outside a renewal is not this service.
            ValidationContext.Instance.AddError(_httpContextAccessor.HttpContext?.ResolveEnglishFallback(code) ?? code.Value, code.Value);
            ValidationContext.Instance.ThrowIfAnyErrors(StatusCodes.Status401Unauthorized);
        }

        // Retrieve claims stored during SetRenewalPrivilegesAsync
        if (_httpContextAccessor.HttpContext?.Items.TryGetValue(CurrentClaimsItemKey, out var claimsObj) is true &&
            claimsObj is List<Claim> claims)
        {
            // Refresh the auth cookie (access token session)
            await CookieAuth.SignInAsync(u =>
            {
                u.Claims.AddRange(claims);
            });
        }

        // Update the refresh token cookie
        if (_httpContextAccessor.HttpContext != null)
        {
            var cookieOptions = new CookieOptions
            {
                HttpOnly = true,
                Secure = _httpContextAccessor.HttpContext?.Request.IsHttps ?? false,
                SameSite = SameSiteMode.Strict,
                Expires = DateTime.UtcNow.AddHours(_refreshTokenValidity)
            };
            // Embed UserId in the cookie so we can recover it when the session expires
            _httpContextAccessor.HttpContext?.Response.Cookies.Append(RefreshTokenCookieName, $"{response.UserId}:{response.RefreshToken}", cookieOptions);
        }
    }

    /// <summary>
    /// validate the incoming refresh request by checking the token and expiry against the
    /// previously stored data. if the token is not valid and a new token pair should
    /// not be created, simply add validation errors using the AddError() method.
    /// the failures you add will be sent to the requesting client. if no failures are added,
    /// validation passes and a new token pair will be created and sent to the client.
    /// </summary>
    /// <param name="req"></param>
    /// <returns></returns>
    public override async Task RefreshRequestValidationAsync(FastEndpoints.Security.TokenRequest req)
    {
        // If no UserId or RefreshToken (e.g. cookie missing/invalid), fail immediately
        if (string.IsNullOrEmpty(req.UserId) || string.IsNullOrEmpty(req.RefreshToken))
            ThrowError(r => r.RefreshToken, "Refresh token is missing or invalid!", StatusCodes.Status401Unauthorized);

        var consumption = await _authTokenService.ConsumeRefreshTokenAsync(req);
        if (!consumption.Consumed)
            ThrowError(r => r.RefreshToken, "Refresh token is invalid!", StatusCodes.Status401Unauthorized);

        // The consumed row has just been deleted, so the tenant it carried is put on the request for the two
        // steps that follow: the claims the renewed session is built from, and the row written for the new
        // refresh token. Taking it from there rather than from the caller is what stops a refresh from
        // honouring a tenant the request asserts for itself.
        if (_httpContextAccessor.HttpContext is { } httpContext)
        {
            RecordSessionTenant(httpContext, consumption.TenantId);
            httpContext.Items[ReplacedSessionIdItemKey] = consumption.SessionId;
            httpContext.Items[SecurityStampItemKey] = consumption.SecurityStamp;
        }
    }

    /// <summary>
    /// mint the renewed session and name it in the jwt when a refresh request is
    /// received and validation has passed. this only applies to renewal/refresh requests
    /// received to the refresh endpoint and not the initial jwt creation.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="privileges"></param>
    /// <returns></returns>
    public override async Task SetRenewalPrivilegesAsync(FastEndpoints.Security.TokenRequest request, UserPrivileges privileges)
    {
        var user = await _userService.GetByIdAsync(Guid.Parse(request.UserId));
        if (user == null)
            this.ThrowError(r => r.UserId, ErrorCodes.UserNotFound);
        if (!user.IsActive)
            this.ThrowError(r => r.UserId, ErrorCodes.UserNotActive);
        // A row issued under credentials that have since changed renews nothing: a password change or reset
        // rotates the stamp, so a refresh token that outlived the revocation - written by a renewal racing
        // it - is refused here at its next use.
        // The session being renewed goes with the refusal: its row is already consumed, so nothing can renew
        // it, and a password change made from this very session leaves its record alone.
        if (ReadSecurityStamp() != user.SecurityStamp)
        {
            if (ReadItem(ReplacedSessionIdItemKey) is { } refusedSessionId)
                await _sessionStore.DeleteAsync(refusedSessionId);
            ThrowError(r => r.RefreshToken, "Refresh token is invalid!", StatusCodes.Status401Unauthorized);
        }

        // The tenant of the session being renewed, read off the refresh-token row a moment ago, and then
        // asked whether this account may still act in it. This is the one place a live session's tenant is
        // re-examined, and it is what makes suspending a tenant or removing a member an eviction at all:
        // the tenant travels on the refresh-token row and is copied onto its successor, so a renewal that
        // did not ask would hand the same tenant back for as long as the session was refreshed.
        var sessionTenantId = ReadSessionTenant();
        var (actingTenantId, actingTenantIdentifier) = await UsableSessionTenantAsync(user, sessionTenantId);

        // Held to the sign-in setting of the tenant the renewed session will act in - or the platform's
        // when it acts in none, the tenant having been dropped above - read as it stands now, so a change
        // to the setting reaches a live session at its next renewal without revoking it.
        var generalSettings = await _settingProvider.GetAsync<GeneralSettings>(actingTenantId);
        if (generalSettings.IsEmailVerificationRequired && !user.IsEmailVerified)
            this.ThrowError(r => r.UserId, ErrorCodes.EmailNotVerified);

        // Only the claims lose the tenant; the row keeps it, because the recorded tenant is left as it was
        // and PersistTokenAsync writes that one forward. The row records which tenant this session belongs
        // to, which is not the same question as whether it may be acted in today - so a tenant that comes
        // back into service, or a membership that is restored, is picked up by the very next renewal
        // instead of costing the caller a fresh sign-in.
        var session = await _sessionIssuer.IssueAsync(user, actingTenantId, actingTenantIdentifier);

        // The renewal replaces the session it renews: the old one is deleted once its successor exists, so
        // an access token still naming it stops working at once. The refresh-token row was already consumed
        // when the request was validated, so a refresh during a session store outage answers 503 and uses
        // up the refresh token: the caller has to sign in again.
        if (ReadItem(ReplacedSessionIdItemKey) is { } replacedSessionId)
            await _sessionStore.DeleteAsync(replacedSessionId);

        // The token and the cookie carry the account and the session and nothing else; what the session
        // grants is read from the store on every request.
        var claims = SessionClaims.ForToken(user.Id, session.SessionId);

        privileges.Claims.AddRange(claims);

        // Store claims in HttpContext items to be used in PersistTokenAsync
        if (_httpContextAccessor.HttpContext != null)
        {
            _httpContextAccessor.HttpContext.Items[CurrentClaimsItemKey] = claims;
            RecordSession(_httpContextAccessor.HttpContext, session, user.SecurityStamp);
        }
    }

    /// <summary>
    /// The tenant the renewed session may act in: the one the expiring session carried, when that tenant
    /// still exists, is not suspended, and the account still belongs to it - and otherwise none.
    /// </summary>
    /// <param name="user">The account the session belongs to.</param>
    /// <param name="tenantId">The tenant the expiring session carried, or <see langword="null"/> for none.</param>
    /// <returns>The tenant to renew into and its normalized identifier, or both <see langword="null"/> when it may no longer be acted in.</returns>
    /// <remarks>
    /// A tenant that may no longer be acted in drops out of the session's claims rather than failing the
    /// renewal. The account keeps its session and is simply left acting in no tenant, which for an ordinary
    /// account is no authority at all, so the web app can offer it another tenant instead of signing it out
    /// over something that was not its doing. The refresh-token row keeps the tenant either way, so a
    /// suspension lifted or a membership restored is picked up by the next renewal.
    /// <para>
    /// Membership is what places an account inside a tenant, whatever its tier: a platform account whose
    /// membership was removed loses the tenant at its next renewal exactly as an ordinary one does, and is
    /// left in platform scope.
    /// </para>
    /// </remarks>
    private async Task<(Guid? Id, string? Identifier)> UsableSessionTenantAsync(User user, Guid? tenantId)
    {
        if (tenantId is not { } sessionTenantId)
        {
            return (null, null);
        }

        // The identifier is read by the same query that settles usability, so recording it on the renewed
        // session costs no read of its own.
        var identifier = await SessionGrants.UsableTenantIdentifierAsync(_dbContext, user.Id, sessionTenantId);

        return identifier is null ? (null, null) : (sessionTenantId, identifier);
    }

    /// <summary>
    /// Reads the tenant recorded for the request being handled. A request that recorded none - an ordinary
    /// sign-in by a user who belongs to no tenant, or who has not chosen between several - issues a session
    /// that acts in no tenant.
    /// </summary>
    /// <returns>The recorded tenant, or <see langword="null"/> when none was recorded.</returns>
    private Guid? ReadSessionTenant()
        => _httpContextAccessor.HttpContext?.Items.TryGetValue(SessionTenantItemKey, out var recorded) is true && recorded is Guid tenantId
            ? tenantId
            : null;

    /// <summary>
    /// Reads the security stamp recorded for the request being handled, or <see langword="null"/> when none was.
    /// </summary>
    private Guid? ReadSecurityStamp()
        => _httpContextAccessor.HttpContext?.Items.TryGetValue(SecurityStampItemKey, out var recorded) is true && recorded is Guid stamp
            ? stamp
            : null;

    /// <summary>
    /// Ends a session that was stored for an issuance now refused, by a stored job when the store fails.
    /// </summary>
    /// <param name="sessionId">The session to end.</param>
    private Task WithdrawAsync(string sessionId)
        => _sessionRevocationService.RevokeNowOrLaterAsync(service => service.EndSessionsAsync(new List<string> { sessionId }, CancellationToken.None));

    /// <summary>
    /// Reads the session recorded for the request being handled, or <see langword="null"/> when none was.
    /// </summary>
    private SessionRecord? ReadSession()
        => _httpContextAccessor.HttpContext?.Items.TryGetValue(SessionItemKey, out var recorded) is true ? recorded as SessionRecord : null;

    /// <summary>
    /// Reads a string recorded for the request being handled, or <see langword="null"/> when none was.
    /// </summary>
    /// <param name="key">The <see cref="HttpContext.Items"/> key it was recorded under.</param>
    private string? ReadItem(string key)
        => _httpContextAccessor.HttpContext?.Items.TryGetValue(key, out var recorded) is true ? recorded as string : null;
}

/// <summary>
/// Global pre-processor that recovers refresh-token information from the
/// <c>refreshToken</c> cookie when it is not provided directly on the request, also
/// falling back to the authenticated user's identifier when needed.
/// </summary>
public class RefreshTokenPreProcessor : IGlobalPreProcessor
{
    public Task PreProcessAsync(IPreProcessorContext context, CancellationToken ct)
    {
        if (context.Request is not FastEndpoints.Security.TokenRequest req)
            return Task.CompletedTask;

        var httpContext = context.HttpContext;

        if (string.IsNullOrEmpty(req.RefreshToken) && httpContext?.Request.Cookies.TryGetValue(TokenService.RefreshTokenCookieName, out var cookieValue) == true)
        {
            // Try to parse "UserId:RefreshToken" format
            var parts = cookieValue!.Split(':');
            if (parts.Length == 2)
            {
                req.UserId = parts[0];
                req.RefreshToken = parts[1];
            }
            else
            {
                // Fallback for legacy cookies or simple token (though UserId will likely be missing)
                req.RefreshToken = cookieValue;
            }

            // Fallback: If UserId is still missing, try to extract from authenticated user principal
            if (string.IsNullOrEmpty(req.UserId) && httpContext.User.Identity?.IsAuthenticated == true)
            {
                var userId = httpContext.User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                             ?? httpContext.User.FindFirst("sub")?.Value;
                if (userId != null) req.UserId = userId;
            }
        }
        return Task.CompletedTask;
    }
}
