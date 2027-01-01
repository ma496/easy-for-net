using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Sessions;
using Backend.Middleware;
using System.Security.Claims;
using RefreshTokenRequest = FastEndpoints.Security.TokenRequest;

namespace Backend.Features.Identity.Endpoints.Account;

/// <summary>
/// Anonymous POST endpoint that renews a session: it spends a refresh token, sent in the body or in the
/// refresh-token cookie, and answers a new session's token pair and cookies.
/// </summary>
/// <remarks>
/// The refresh row is all a renewal has to go on, since the access token has expired by then. It records the
/// tenant the session belongs to, which is not the same question as whether the account may act there today: a
/// tenant that is suspended, deleted or left drops out of the renewed session rather than failing the renewal,
/// and the row written for that session keeps it, so a later renewal returns to the tenant once the account may
/// act there again. A platform account loses a tenant it has left exactly as an ordinary one does.
/// </remarks>
sealed class RefreshTokenEndpoint(IUserService userService,
                                  AppDbContext dbContext,
                                  IAuthTokenService authTokenService,
                                  ISessionIssuer sessionIssuer,
                                  ISessionStore sessionStore,
                                  ISessionRevocationService sessionRevocationService) : Endpoint<RefreshTokenRequest, TokenResponse>
{
    public override void Configure()
    {
        Post("refresh-token");
        Group<AccountGroup>();
        // A refresh redeems a secret, so it is counted per address as sign-in is.
        Options(x => x.RequireRateLimiting(RateLimitPolicies.AuthStrict));
        AllowAnonymous();
    }

    public override async Task HandleAsync(RefreshTokenRequest req, CancellationToken c)
    {
        ReadCookie(req);
        if (string.IsNullOrEmpty(req.UserId) || string.IsNullOrEmpty(req.RefreshToken))
            ThrowError(r => r.RefreshToken, "Refresh token is missing or invalid!", StatusCodes.Status401Unauthorized);

        // Nothing from here on is cancellable: the refresh token is spent, so a caller that goes away must not
        // leave its session half renewed.
        var consumption = await authTokenService.ConsumeRefreshTokenAsync(req, CancellationToken.None);
        if (!consumption.Consumed)
            ThrowError(r => r.RefreshToken, "Refresh token is invalid!", StatusCodes.Status401Unauthorized);

        try
        {
            var issued = await RenewAsync(Guid.Parse(req.UserId), consumption);
            Response = issued.Tokens.ToResponse();
        }
        catch (ValidationFailureException)
        {
            // Nothing can renew the session any more, so its access token must not go on working by itself. This
            // is the renewal's to do and not the issuer's: a switch refused by the same rule leaves its session alone.
            await EndRefusedSessionAsync(consumption.SessionId);
            throw;
        }
    }

    /// <summary>
    /// Issues the session that replaces the one a refresh token was spent for, unless its account is refused.
    /// </summary>
    private async Task<IssuedSession> RenewAsync(Guid userId, RefreshTokenConsumption consumption)
    {
        var user = await userService.GetByIdAsync(userId);
        if (user == null)
            this.ThrowError(r => r.UserId, ErrorCodes.UserNotFound);
        if (!user.IsActive)
            this.ThrowError(r => r.UserId, ErrorCodes.UserNotActive);
        // A password change or reset rotates the stamp, so a row that outlived the revocation - written by a
        // renewal racing it - renews nothing.
        if (user.SecurityStamp != consumption.SecurityStamp)
            ThrowError(r => r.RefreshToken, "Refresh token is invalid!", StatusCodes.Status401Unauthorized);

        var actingTenantIdentifier = consumption.TenantId is { } recordedTenantId
            ? await SessionGrants.UsableTenantIdentifierAsync(dbContext, user.Id, recordedTenantId, CancellationToken.None)
            : null;
        var scope = new SessionScope(actingTenantIdentifier is null ? null : consumption.TenantId, actingTenantIdentifier)
        {
            RecordedTenantId = consumption.TenantId
        };

        return await sessionIssuer.IssueAsync(
            user, scope, new ReplacedSession(consumption.SessionId, consumption.SecurityStamp), CancellationToken.None);
    }

    /// <summary>
    /// Ends the session a refused renewal came from. A store that cannot be reached is answered with 503, and
    /// the session ended by a stored job: its refresh token is spent, so trying the renewal again would not.
    /// </summary>
    private async Task EndRefusedSessionAsync(string? sessionId)
    {
        if (sessionId is null)
            return;

        try
        {
            await sessionStore.DeleteAsync(sessionId, CancellationToken.None);
        }
        catch (SessionStoreUnavailableException)
        {
            await sessionRevocationService.RevokeNowOrLaterAsync(service => service.EndSessionsAsync(new List<string> { sessionId }, CancellationToken.None));
            throw;
        }
    }

    /// <summary>
    /// Fills in a request that names no refresh token from the refresh-token cookie, and the account from the
    /// caller's session when the cookie holds the token alone.
    /// </summary>
    private void ReadCookie(RefreshTokenRequest req)
    {
        if (!string.IsNullOrEmpty(req.RefreshToken)
            || !HttpContext.Request.Cookies.TryGetValue(RefreshTokenCookie.Name, out var cookieValue))
            return;

        var parts = cookieValue.Split(':');
        if (parts.Length == 2)
        {
            req.UserId = parts[0];
            req.RefreshToken = parts[1];
        }
        else
        {
            req.RefreshToken = cookieValue;
        }

        if (string.IsNullOrEmpty(req.UserId) && User.Identity?.IsAuthenticated == true)
            req.UserId = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value ?? string.Empty;
    }
}
