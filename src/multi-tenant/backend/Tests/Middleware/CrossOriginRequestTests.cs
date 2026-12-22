using Backend.Features.Identity.Endpoints.Account;
using Backend.Features.Security.Endpoints.Security;
using Backend.Middleware;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Options;
using TokenRequest = Backend.Features.Identity.Endpoints.Account.TokenRequest;

namespace Backend.Tests.Middleware;

/// <summary>
/// Tests for <see cref="CrossOriginRequestMiddleware"/>: a POST, PUT, PATCH or DELETE carrying the auth
/// cookie or the refresh-token cookie is refused with 403 <c>crossOriginRequest</c> when its
/// <c>Origin</c> (or, without one, its <c>Referer</c>) is not the request's own origin, and everything
/// else is let through.
/// </summary>
/// <remarks>
/// Each test signs in a session of its own through a client that keeps no cookies, and sends the cookies
/// that sign-in set by hand, so what a request carries is exactly what the test names. The test server
/// answers on <c>http://localhost</c>, which is the request's own origin here.
/// </remarks>
public class CrossOriginRequestTests(App app) : AppTestsBase(app)
{
    private const string ForeignOrigin = "https://evil.example";
    private const string RefreshRoute = "api/account/refresh-token";

    /// <summary>A cookie-authenticated POST from another origin is refused before the endpoint runs.</summary>
    [Fact]
    public async Task Cookie_Post_From_A_Foreign_Origin_Is_Refused()
    {
        var signIn = await SignInAsync();
        using var client = CookieClient(signIn.AuthCookie, signIn.RefreshCookie);
        client.DefaultRequestHeaders.Add("Origin", ForeignOrigin);

        var (response, refusal) = await client.POSTAsync<SignoutEndpoint, ProblemDetails>();

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        refusal.Errors.Select(error => error.Code).Should().Equal(ErrorCodes.CrossOriginRequest.Value);
        refusal.Errors.Single().Reason.Should().NotBeNullOrWhiteSpace().And.NotBe(ErrorCodes.CrossOriginRequest.Value);

        using var sameSession = CookieClient(signIn.AuthCookie);
        (await sameSession.GETAsync<GetInfoEndpoint, ProblemDetails>()).Response.StatusCode.Should().Be(HttpStatusCode.OK,
            "the refused sign-out never reached the endpoint, so the session still stands");
    }

    /// <summary>The same POST from the host's own origin goes through.</summary>
    [Fact]
    public async Task Cookie_Post_From_The_Own_Origin_Succeeds()
    {
        var signIn = await SignInAsync();
        using var client = CookieClient(signIn.AuthCookie, signIn.RefreshCookie);
        client.DefaultRequestHeaders.Add("Origin", OwnOrigin(client));

        var (response, _) = await client.POSTAsync<SignoutEndpoint, EmptyResponse>();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>
    /// The origin is compared by scheme, host and port: a default port written out matches, the host's case
    /// does not matter, and another scheme or port is another origin.
    /// </summary>
    [Theory]
    [InlineData("http://localhost:80", HttpStatusCode.OK)]
    [InlineData("HTTP://LOCALHOST", HttpStatusCode.OK)]
    [InlineData("http://localhost/", HttpStatusCode.OK)]
    [InlineData("https://localhost", HttpStatusCode.Forbidden)]
    [InlineData("http://localhost:8080", HttpStatusCode.Forbidden)]
    [InlineData("http://localhost.evil.example", HttpStatusCode.Forbidden)]
    [InlineData("null", HttpStatusCode.Forbidden)]
    [InlineData("not a url", HttpStatusCode.Forbidden)]
    public async Task Origin_Is_Compared_By_Scheme_Host_And_Port(string origin, HttpStatusCode expected)
    {
        var signIn = await SignInAsync();
        using var client = CookieClient(signIn.AuthCookie);
        client.DefaultRequestHeaders.TryAddWithoutValidation("Origin", origin);

        var (response, _) = await client.POSTAsync<SignoutEndpoint, ProblemDetails>();

        response.StatusCode.Should().Be(expected);
    }

    /// <summary>Without an <c>Origin</c>, a <c>Referer</c> on the host's own origin lets the request through.</summary>
    [Fact]
    public async Task Cookie_Post_With_Only_A_Matching_Referer_Succeeds()
    {
        var signIn = await SignInAsync();
        using var client = CookieClient(signIn.AuthCookie, signIn.RefreshCookie);
        client.DefaultRequestHeaders.Referrer = new Uri($"{OwnOrigin(client)}/users?page=2");

        var (response, _) = await client.POSTAsync<SignoutEndpoint, EmptyResponse>();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>Without an <c>Origin</c>, a <c>Referer</c> on another origin is refused.</summary>
    [Fact]
    public async Task Cookie_Post_With_Only_A_Foreign_Referer_Is_Refused()
    {
        var signIn = await SignInAsync();
        using var client = CookieClient(signIn.AuthCookie);
        client.DefaultRequestHeaders.Referrer = new Uri($"{ForeignOrigin}/page");

        var (response, refusal) = await client.POSTAsync<SignoutEndpoint, ProblemDetails>();

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        refusal.Errors.Select(error => error.Code).Should().Equal(ErrorCodes.CrossOriginRequest.Value);
    }

    /// <summary><c>Origin</c> is what is judged when both are present: a matching <c>Referer</c> does not excuse a foreign one.</summary>
    [Fact]
    public async Task Foreign_Origin_Is_Refused_Whatever_The_Referer()
    {
        var signIn = await SignInAsync();
        using var client = CookieClient(signIn.AuthCookie);
        client.DefaultRequestHeaders.Add("Origin", ForeignOrigin);
        client.DefaultRequestHeaders.Referrer = new Uri($"{OwnOrigin(client)}/users");

        var (response, _) = await client.POSTAsync<SignoutEndpoint, ProblemDetails>();

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    /// <summary>A cookie-carrying POST with neither header - a non-browser client - is let through.</summary>
    [Fact]
    public async Task Cookie_Post_With_Neither_Header_Succeeds()
    {
        var signIn = await SignInAsync();
        using var client = CookieClient(signIn.AuthCookie, signIn.RefreshCookie);

        var (response, _) = await client.POSTAsync<SignoutEndpoint, EmptyResponse>();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>A bearer request carrying no cookie is not checked, whatever its origin.</summary>
    [Fact]
    public async Task Bearer_Post_From_A_Foreign_Origin_Succeeds()
    {
        var signIn = await SignInAsync();
        using var client = App.CreateClient(new ClientOptions { HandleCookies = false });
        client.DefaultRequestHeaders.Authorization = new("Bearer", signIn.Tokens.AccessToken);
        client.DefaultRequestHeaders.Add("Origin", ForeignOrigin);

        var (response, _) = await client.POSTAsync<SignoutEndpoint, EmptyResponse>();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>
    /// A bearer header beside a cookie excuses nothing: a CORS-allowed origin may send any header with the
    /// visitor's cookies, and the refresh reads the refresh-token cookie whatever the header says, so the
    /// refresh cookie with a made-up bearer token from a foreign origin is refused.
    /// </summary>
    [Fact]
    public async Task Refresh_Cookie_With_A_Bearer_Header_From_A_Foreign_Origin_Is_Refused()
    {
        var signIn = await SignInAsync();
        using var client = CookieClient(signIn.RefreshCookie);
        client.DefaultRequestHeaders.Authorization = new("Bearer", "x");
        client.DefaultRequestHeaders.Add("Origin", ForeignOrigin);

        var (response, refusal) = await client.POSTAsync<FastEndpoints.Security.TokenRequest, ProblemDetails>(
            RefreshRoute, new FastEndpoints.Security.TokenRequest { UserId = signIn.Tokens.UserId });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        refusal.Errors.Select(error => error.Code).Should().Equal(ErrorCodes.CrossOriginRequest.Value);
    }

    /// <summary>An anonymous POST carrying no cookie is not checked, whatever its origin.</summary>
    [Fact]
    public async Task Anonymous_Post_Without_A_Cookie_Is_Unaffected()
    {
        using var client = App.CreateClient(new ClientOptions { HandleCookies = false });
        client.DefaultRequestHeaders.Add("Origin", ForeignOrigin);

        var (response, _) = await client.POSTAsync<TokenEndpoint, TokenRequest, TokenResponse>(
            new() { Username = TestUsers.TenantAdminUsername, Password = TestUsers.AdminPassword });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>A GET is not checked, cookie or not, whatever its origin.</summary>
    [Fact]
    public async Task Cookie_Get_From_A_Foreign_Origin_Is_Unaffected()
    {
        var signIn = await SignInAsync();
        using var client = CookieClient(signIn.AuthCookie, signIn.RefreshCookie);
        client.DefaultRequestHeaders.Add("Origin", ForeignOrigin);

        var (response, _) = await client.GETAsync<GetInfoEndpoint, UserGetInfoResponse>();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>
    /// The refresh-token cookie alone is enough to be checked: a refresh from another origin is refused,
    /// and the same refresh from the host's own origin renews the session.
    /// </summary>
    [Fact]
    public async Task Refresh_Token_Cookie_Is_Checked_Too()
    {
        var signIn = await SignInAsync();
        var refresh = new FastEndpoints.Security.TokenRequest { UserId = signIn.Tokens.UserId };

        using var foreign = CookieClient(signIn.RefreshCookie);
        foreign.DefaultRequestHeaders.Add("Origin", ForeignOrigin);
        var (refused, refusal) = await foreign.POSTAsync<FastEndpoints.Security.TokenRequest, ProblemDetails>(RefreshRoute, refresh);
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        refusal.Errors.Select(error => error.Code).Should().Equal(ErrorCodes.CrossOriginRequest.Value);

        using var own = CookieClient(signIn.RefreshCookie);
        own.DefaultRequestHeaders.Add("Origin", OwnOrigin(own));
        var (renewed, _) = await own.POSTAsync<FastEndpoints.Security.TokenRequest, TokenResponse>(RefreshRoute, refresh);
        renewed.StatusCode.Should().Be(HttpStatusCode.OK, "the refused refresh did not spend the token, and the page's own refresh goes through");
    }

    /// <summary>
    /// The CSP report endpoint is exempt: a browser may attach the cookie to a report from another origin,
    /// and the endpoint reads no identity.
    /// </summary>
    [Fact]
    public async Task Csp_Report_From_A_Foreign_Origin_With_A_Cookie_Is_Accepted()
    {
        var signIn = await SignInAsync();
        using var client = CookieClient(signIn.AuthCookie, signIn.RefreshCookie);
        client.DefaultRequestHeaders.Add("Origin", "null");
        var route = $"{App.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["RoutePrefix"]}/security/csp-report".TrimStart('/');

        var response = await client.PostAsync(
            route,
            new StringContent("""{"csp-report":{"violated-directive":"img-src"}}""", System.Text.Encoding.UTF8, "application/csp-report"),
            TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, $"{nameof(CspReportEndpoint)} is marked {nameof(CrossOriginAllowed)}");
    }

    private sealed record SignedIn(TokenResponse Tokens, string AuthCookie, string RefreshCookie);

    /// <summary>Signs a fresh session in as the default tenant's administrator and returns its token and cookies.</summary>
    private async Task<SignedIn> SignInAsync()
    {
        using var client = App.CreateClient(new ClientOptions { HandleCookies = false });
        var (response, tokens) = await client.POSTAsync<TokenEndpoint, TokenRequest, TokenResponse>(
            new() { Username = TestUsers.TenantAdminUsername, Password = TestUsers.AdminPassword });
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var authCookieName = Service<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme).Cookie.Name!;
        var cookies = response.Headers.GetValues("Set-Cookie").Select(header => header.Split(';')[0]).ToList();

        return new(
            tokens,
            cookies.Single(pair => pair.StartsWith(authCookieName + "=", StringComparison.Ordinal)),
            // sign-in appends the refresh-token cookie from both the token service and the endpoint; the browser keeps the last
            cookies.Last(pair => pair.StartsWith(TokenService.RefreshTokenCookieName + "=", StringComparison.Ordinal)));
    }

    /// <summary>A client sending exactly the given cookies and keeping none it is sent.</summary>
    private HttpClient CookieClient(params string[] cookies)
    {
        var client = App.CreateClient(new ClientOptions { HandleCookies = false });
        client.DefaultRequestHeaders.Add("Cookie", string.Join("; ", cookies));
        return client;
    }

    /// <summary>The origin the test server answers on: the request's own origin.</summary>
    private static string OwnOrigin(HttpClient client) => client.BaseAddress!.GetLeftPart(UriPartial.Authority);
}
