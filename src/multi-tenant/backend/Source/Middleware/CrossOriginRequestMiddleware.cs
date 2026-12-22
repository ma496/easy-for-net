using RefreshTokenIssuer = Backend.Features.Identity.Endpoints.Account.TokenService;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Net.Http.Headers;

namespace Backend.Middleware;

/// <summary>
/// Refuses, with 403 <c>crossOriginRequest</c>, a state-changing request (POST, PUT, PATCH or DELETE)
/// that carries the auth cookie or the refresh-token cookie and was sent from another origin than the one
/// it was made to.
/// </summary>
/// <remarks>
/// <para>
/// The cookies are <c>SameSite=Strict</c>, which keeps them off a request from another <em>site</em> but
/// not from another origin on the same site: a sibling host (another tenant's, or a <c>docs.</c> page
/// running someone else's script) can make a visitor's browser post to this host with the visitor's
/// cookies. A browser names the page a request came from in <c>Origin</c>, so the request is admitted only
/// when that origin - or, when a request carries no <c>Origin</c>, its <c>Referer</c>'s - is the request's
/// own: the same scheme, host (ignoring case) and port, a default port written or not, after the forwarded
/// headers have put the visitor's scheme and host on the request. It is never one of the CORS policy's
/// <c>Web</c> domains, so a web app reaching the API on another origin is refused every cookie-carrying
/// write. <c>Origin: null</c> (a sandboxed frame,
/// an opaque origin) matches nothing and is refused.
/// </para>
/// <para>
/// A request with neither header is admitted. Non-browser clients send neither and carry no ambient
/// cookie a third party could borrow, and a browser always sends <c>Origin</c> on a cross-origin request
/// that changes state, so a missing pair never comes from the case this guards against.
/// </para>
/// <para>
/// Not checked: a request carrying neither cookie (nothing ambient to borrow), a bearer one included. A
/// bearer header beside a cookie excuses nothing: the CORS policy lets its allowed origins send any header
/// with credentials, and the refresh endpoint reads the cookie whatever the header says. A non-browser
/// bearer client sends no <c>Origin</c> or <c>Referer</c>, and passes that way instead. Exempt: an
/// endpoint marked with <see cref="CrossOriginAllowed"/> (the CSP
/// report endpoint, which reads no identity), and the notification hub's endpoints, which keep their own
/// check (<c>NotificationHubOriginMiddleware</c>).
/// </para>
/// <para>
/// Registered after the rate limiter, so the 503 of a session store outage, the 403 of a session on the
/// wrong host and the 429 of an exhausted limit all come first, and before authorization and every
/// endpoint. The refusal reads only headers and writes the shipped text for the request's culture
/// (<see cref="CodedErrorResponse.WriteShippedAsync"/>), so it costs no database work however many
/// arrive.
/// </para>
/// </remarks>
/// <param name="next">The next middleware in the pipeline.</param>
public sealed class CrossOriginRequestMiddleware(RequestDelegate next)
{
    /// <summary>
    /// Refuses a cookie-carrying state-changing request from another origin and passes everything else on.
    /// </summary>
    /// <param name="context">The request being handled.</param>
    /// <param name="cookieOptions">Names the auth cookie.</param>
    public async Task InvokeAsync(HttpContext context, IOptionsMonitor<CookieAuthenticationOptions> cookieOptions)
    {
        var authCookieName = cookieOptions.Get(CookieAuthenticationDefaults.AuthenticationScheme).Cookie.Name;
        if (IsChecked(context, authCookieName) && !IsSameOrigin(context.Request))
        {
            await CodedErrorResponse.WriteShippedAsync(context, StatusCodes.Status403Forbidden, ErrorCodes.CrossOriginRequest, context.RequestAborted);
            return;
        }

        await next(context);
    }

    /// <summary>
    /// Whether the request is one this check judges: state-changing, carrying a cookie a third party could
    /// borrow, and not on an exempt endpoint.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <param name="authCookieName">The auth cookie's name.</param>
    /// <returns><see langword="true"/> when its origin must be the request's own.</returns>
    internal static bool IsChecked(HttpContext context, string? authCookieName)
    {
        var request = context.Request;
        if (!HttpMethods.IsPost(request.Method)
            && !HttpMethods.IsPut(request.Method)
            && !HttpMethods.IsPatch(request.Method)
            && !HttpMethods.IsDelete(request.Method))
        {
            return false;
        }

        // An Authorization header excuses nothing: a CORS-allowed origin may send one alongside the cookies,
        // and an endpoint such as the refresh reads the cookie whatever the header says.
        var hasAuthCookie = authCookieName is not null && request.Cookies.ContainsKey(authCookieName);
        if (!hasAuthCookie && !request.Cookies.ContainsKey(RefreshTokenIssuer.RefreshTokenCookieName))
        {
            return false;
        }

        var metadata = context.GetEndpoint()?.Metadata;
        return metadata?.GetMetadata<CrossOriginAllowed>() is null
               && metadata?.GetMetadata<HubMetadata>() is null;
    }

    /// <summary>
    /// Whether the request was sent from its own origin: its <c>Origin</c>, or without one its
    /// <c>Referer</c>, names the request's scheme, host and port - or neither header is present.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns><see langword="true"/> when the request may proceed.</returns>
    internal static bool IsSameOrigin(HttpRequest request)
    {
        var origin = request.Headers.Origin;
        if (!string.IsNullOrEmpty(origin.ToString()))
        {
            return origin.Count == 1 && Matches(origin.ToString(), request);
        }

        var referer = request.Headers.Referer;
        if (!string.IsNullOrEmpty(referer.ToString()))
        {
            return referer.Count == 1 && Matches(referer.ToString(), request);
        }

        // Neither header: a non-browser client, which carries no ambient cookie of a visitor's. A browser
        // sends Origin on every cross-origin request that changes state, so this is never the case refused
        // above.
        return true;
    }

    /// <summary>
    /// Whether an absolute http(s) URL names the request's own origin: the scheme and port exactly, a
    /// default port written or not, the host ignoring case. <c>null</c> and anything unparsable do not.
    /// </summary>
    private static bool Matches(string value, HttpRequest request)
    {
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        return string.Equals(uri.Scheme, request.Scheme, StringComparison.OrdinalIgnoreCase)
               && string.Equals(uri.Host, request.Host.Host, StringComparison.OrdinalIgnoreCase)
               && uri.Port == RequestPort(request);
    }

    /// <summary>The port the request was made to: the one its host names, else its scheme's default.</summary>
    private static int RequestPort(HttpRequest request)
        => request.Host.Port
           ?? (string.Equals(request.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ? 443
               : string.Equals(request.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ? 80
               : -1);
}

/// <summary>
/// Endpoint metadata exempting an endpoint from <see cref="CrossOriginRequestMiddleware"/>: for an
/// anonymous endpoint that reads no identity and that a browser may legitimately post to from another
/// origin with the visitor's cookies attached. Add it with
/// <c>Options(x =&gt; x.WithMetadata(new CrossOriginAllowed()))</c>.
/// </summary>
public sealed class CrossOriginAllowed;
