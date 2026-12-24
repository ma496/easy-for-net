using Backend.Features.Audit.Core;
using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Sessions;

namespace Backend.Features.Identity.Endpoints.Account;

/// <summary>
/// Authenticated POST endpoint that signs the current user out by deleting the session it is
/// signed in with, revoking its refresh tokens and clearing the auth cookie and the refresh-token
/// cookie.
/// </summary>
sealed class SignoutEndpoint(ICurrentUserService currentUserService,
                             IAuthTokenService authTokenService,
                             ISessionRevocationService sessionRevocationService,
                             IAuditRecorder auditRecorder)
    : EndpointWithoutRequest<EmptyResponse>
{
    public override void Configure()
    {
        Post("signout");
        Group<AccountGroup>();
    }

    public override async Task HandleAsync(CancellationToken c)
    {
        // Only the session being signed out of ends: the account's sessions on other devices carry on.
        // Nothing below is cancellable: a caller that goes away part-way has still asked to be signed out.
        var userId = currentUserService.GetCurrentUserId();
        var sessionId = SessionClaims.ReadSessionId(User);
        if (userId.HasValue && sessionId is not null)
        {
            await authTokenService.RevokeSessionAsync(userId.Value, sessionId, CancellationToken.None);
        }

        // A pair stored before rows named their session is reached through the refresh token the browser
        // presents instead.
        if (userId.HasValue
            && HttpContext.Request.Cookies.TryGetValue(TokenService.RefreshTokenCookieName, out var cookieValue)
            && !string.IsNullOrWhiteSpace(cookieValue))
        {
            var separatorIndex = cookieValue.IndexOf(':');
            await authTokenService.RevokeRefreshTokenAsync(userId.Value, cookieValue[(separatorIndex + 1)..], CancellationToken.None);
        }

        // The session the caller is signing out of is deleted too, not only its refresh tokens: the access
        // token it signs out with must stop working now, not when it would have expired. When the store fails
        // here, a stored job deletes it instead and the sign-out still succeeds.
        if (sessionId is not null)
        {
            await sessionRevocationService.RevokeNowOrLaterAsync(service => service.EndSessionsAsync(new List<string> { sessionId }, CancellationToken.None));
        }

        await CookieAuth.SignOutAsync();
        HttpContext.Response.Cookies.Delete("refreshToken");

        if (userId.HasValue)
        {
            var account = new AuditAccount(userId.Value, currentUserService.GetCurrentUsername() ?? string.Empty);
            await auditRecorder.RecordAsync(AuditEvent.InSession(AuditAction.SignedOut, account));
        }

        await Send.OkAsync(c);
    }
}
