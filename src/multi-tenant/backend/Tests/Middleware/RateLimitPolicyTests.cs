using System.Net.Http.Json;
using System.Text;
using Backend.Features.FileManagement.Endpoints.Files;
using Backend.Features.Identity.Endpoints.Account;
using Backend.Features.Identity.Endpoints.Roles;
using Backend.Features.Localization.Endpoints.Localization;
using Backend.Features.Notifications.Endpoints.Notifications;
using Backend.Features.Security.Endpoints.Security;
using Backend.Features.Tenancy.Endpoints.Tenants;
using Microsoft.AspNetCore.Http;
using TokenRequest = Backend.Features.Identity.Endpoints.Account.TokenRequest;

namespace Backend.Tests.Middleware;

/// <summary>
/// Tests the named rate-limit policies (<see cref="Backend.Middleware.RateLimitPolicies"/>) on the
/// low-limit host: each endpoint that opts into one answers 429 <c>tooManyRequests</c> once its own limit
/// is passed, well before the global one, while a request under it is answered as usual.
/// </summary>
public class RateLimitPolicyTests(RateLimitedApp app) : RateLimitedAppTestsBase(app)
{
    /// <summary>
    /// Verifies that sign-in is counted per address under <c>auth-strict</c>: a valid sign-in and failed
    /// ones up to the limit are answered, and the next attempt from that address is refused.
    /// </summary>
    [Fact]
    public async Task Sign_In_Is_Refused_Past_Auth_Strict()
    {
        var user = await CreateTenantUserAsync(TestTenants.BootstrapTenantId);
        var client = AnonymousClient(NewClientAddress());

        var (signedIn, _) = await client.POSTAsync<TokenEndpoint, TokenRequest, TokenResponse>(
            new() { Username = user.Username, Password = TestUsers.DefaultPassword });
        signedIn.StatusCode.Should().Be(HttpStatusCode.OK, "the first attempt is within the limit");

        for (var i = 1; i < RateLimitedApp.AuthStrictPermitLimit; i++)
        {
            var (failed, _) = await client.POSTAsync<TokenEndpoint, TokenRequest, ProblemDetails>(UnknownAccount());
            failed.StatusCode.Should().Be(HttpStatusCode.BadRequest, "attempt {0} is within the limit", i + 1);
        }

        var (refused, problem) = await client.POSTAsync<TokenEndpoint, TokenRequest, ProblemDetails>(
            new() { Username = user.Username, Password = TestUsers.DefaultPassword });

        AssertTooManyRequests(refused, problem);

        var (elsewhere, _) = await AnonymousClient(NewClientAddress())
            .POSTAsync<TokenEndpoint, TokenRequest, TokenResponse>(new() { Username = user.Username, Password = TestUsers.DefaultPassword });
        elsewhere.StatusCode.Should().Be(HttpStatusCode.OK, "another address has a bucket of its own");
    }

    /// <summary>
    /// Verifies that the refresh-token endpoint, configured through the refresh-token service rather than
    /// an endpoint class, is counted under <c>auth-strict</c> too.
    /// </summary>
    [Fact]
    public async Task Refresh_Is_Refused_Past_Auth_Strict()
    {
        var client = AnonymousClient(NewClientAddress());
        var request = new FastEndpoints.Security.TokenRequest { UserId = Guid.NewGuid().ToString(), RefreshToken = "not-a-refresh-token" };

        for (var i = 0; i < RateLimitedApp.AuthStrictPermitLimit; i++)
        {
            var (answered, _) = await client.POSTAsync<FastEndpoints.Security.TokenRequest, ProblemDetails>(RefreshRoute, request);
            answered.StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests, "attempt {0} is within the limit", i + 1);
        }

        var (refused, problem) = await client.POSTAsync<FastEndpoints.Security.TokenRequest, ProblemDetails>(RefreshRoute, request);

        AssertTooManyRequests(refused, problem);
    }

    /// <summary>
    /// Verifies that mail-sending endpoints are counted per address under <c>email-send</c>.
    /// </summary>
    [Fact]
    public async Task Forget_Password_Is_Refused_Past_Email_Send()
    {
        var client = AnonymousClient(NewClientAddress());

        for (var i = 0; i < RateLimitedApp.EmailSendPermitLimit; i++)
        {
            var (answered, _) = await client.POSTAsync<ForgetPasswordEndpoint, ForgetPasswordRequest, ProblemDetails>(
                new() { Email = UnknownEmail() });
            answered.StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests, "request {0} is within the limit", i + 1);
        }

        var (refused, problem) = await client.POSTAsync<ForgetPasswordEndpoint, ForgetPasswordRequest, ProblemDetails>(
            new() { Email = UnknownEmail() });

        AssertTooManyRequests(refused, problem);
    }

    /// <summary>
    /// Verifies that uploads are counted per caller in the <c>upload</c> token bucket: the bucket's
    /// uploads are stored, and the next one is refused.
    /// </summary>
    [Fact]
    public async Task Upload_Is_Refused_Past_The_Upload_Bucket()
    {
        await SignInAsNewAccountAsync();

        for (var i = 0; i < RateLimitedApp.UploadTokenLimit; i++)
        {
            var (uploaded, file) = await Client.POSTAsync<FileUploadEndpoint, FileUploadRequest, FileUploadResponse>(
                UploadRequest(), sendAsFormData: true);
            DeleteAfterTest(file);
            uploaded.StatusCode.Should().Be(HttpStatusCode.OK, "upload {0} is within the bucket", i + 1);
        }

        var (refused, problem) = await Client.POSTAsync<FileUploadEndpoint, FileUploadRequest, ProblemDetails>(
            UploadRequest(), sendAsFormData: true);

        AssertTooManyRequests(refused, problem);
    }

    /// <summary>
    /// Verifies that a list request asking for every row is counted per caller under <c>export</c> -
    /// on an endpoint that declares no policy of its own - while a paged request of the same list is
    /// never counted and keeps working once the export allowance is spent.
    /// </summary>
    [Fact]
    public async Task Export_Is_Refused_Past_Its_Limit_While_Paging_Keeps_Working()
    {
        await SignInAsNewAccountAsync();

        for (var i = 0; i < RateLimitedApp.ExportPermitLimit; i++)
        {
            var (exported, _) = await Client.GETAsync<NotificationListEndpoint, NotificationListRequest, NotificationListResponse>(
                new() { All = true });
            exported.StatusCode.Should().Be(HttpStatusCode.OK, "export {0} is within the limit", i + 1);
        }

        var (refused, problem) = await Client.GETAsync<NotificationListEndpoint, NotificationListRequest, ProblemDetails>(
            new() { All = true });

        AssertTooManyRequests(refused, problem);

        for (var i = 0; i < RateLimitedApp.ExportPermitLimit + 1; i++)
        {
            var (paged, _) = await Client.GETAsync<NotificationListEndpoint, NotificationListRequest, NotificationListResponse>(
                new() { Page = 1, PageSize = 10 });
            paged.StatusCode.Should().Be(HttpStatusCode.OK, "a paged request is never counted as an export");
        }
    }

    /// <summary>
    /// Verifies that the role list the role pickers page through keeps answering once the caller's export
    /// allowance is spent: only a request asking for every row is counted.
    /// </summary>
    [Fact]
    public async Task Paged_Role_List_Keeps_Working_Once_Export_Is_Spent()
    {
        var roleId = await CreateTenantRoleAsync(TestTenants.BootstrapTenantId, Allow.Role_View);
        var user = await CreateTenantUserAsync(TestTenants.BootstrapTenantId, roleId);
        await SignInAsAsync(user.Username);

        for (var i = 0; i < RateLimitedApp.ExportPermitLimit; i++)
        {
            var (exported, _) = await Client.GETAsync<RoleListEndpoint, RoleListRequest, RoleListResponse>(new() { All = true });
            exported.StatusCode.Should().Be(HttpStatusCode.OK, "export {0} is within the limit", i + 1);
        }

        var (refused, problem) = await Client.GETAsync<RoleListEndpoint, RoleListRequest, ProblemDetails>(new() { All = true });
        AssertTooManyRequests(refused, problem);

        for (var i = 0; i < RateLimitedApp.ExportPermitLimit + 1; i++)
        {
            var (paged, roles) = await Client.GETAsync<RoleListEndpoint, RoleListRequest, RoleListResponse>(
                new() { Page = 1, PageSize = 10, Search = "a" });
            paged.StatusCode.Should().Be(HttpStatusCode.OK, "a paged request is never counted as an export");
            roles.Should().NotBeNull();
        }
    }

    /// <summary>
    /// Verifies that a public read is counted per address under <c>public</c> alone: it is answered past
    /// the global figure, up to its own, and refused after that.
    /// </summary>
    [Fact]
    public async Task Public_Read_Is_Refused_Past_Its_Own_Limit()
    {
        var client = AnonymousClient(NewClientAddress());

        for (var i = 0; i < RateLimitedApp.PublicPermitLimit; i++)
        {
            var (answered, _) = await client.GETAsync<ResourcesGetEndpoint, ResourcesGetRequest, ResourcesGetResponse>(new() { Culture = "en" });
            answered.StatusCode.Should().Be(HttpStatusCode.OK, "request {0} is within the public limit, past the global one or not", i + 1);
        }

        var (refused, problem) = await client.GETAsync<ResourcesGetEndpoint, ResourcesGetRequest, ProblemDetails>(new() { Culture = "en" });

        AssertTooManyRequests(refused, problem);
    }

    /// <summary>
    /// Verifies that an address that has spent its global allowance is still answered on the public
    /// routes the web server renders every page with - translations and the tenant host - so its pages
    /// keep rendering rather than showing raw translation keys.
    /// </summary>
    [Fact]
    public async Task Public_Reads_Survive_A_Spent_Global_Allowance()
    {
        var client = AnonymousClient(NewClientAddress());
        for (var i = 0; i < RateLimitedApp.GlobalPermitLimit; i++)
        {
            await client.GETAsync<GetInfoEndpoint, ProblemDetails>();
        }

        var (globallyRefused, _) = await client.GETAsync<GetInfoEndpoint, ProblemDetails>();
        globallyRefused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests, "the address has spent its global allowance");

        var (translations, _) = await client.GETAsync<ResourcesGetEndpoint, ResourcesGetRequest, ResourcesGetResponse>(new() { Culture = "en" });
        translations.StatusCode.Should().Be(HttpStatusCode.OK, "translations are counted by the public policy alone");

        var (host, _) = await client.GETAsync<TenantHostGetEndpoint, TenantHostGetResponse>();
        host.StatusCode.Should().Be(HttpStatusCode.OK, "the tenant host is counted by the public policy alone");

        var (tlsAllowed, _) = await client.GETAsync<TenantTlsAllowedEndpoint, TenantTlsAllowedRequest, ProblemDetails>(new() { Domain = "unknown.example.com" });
        tlsAllowed.StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests, "the TLS check is counted by the public policy alone");
    }

    /// <summary>
    /// Verifies that the CSP report endpoint is counted per address under its own <c>csp-report</c> limit,
    /// well below the global one: reports up to it are taken, and the next is refused.
    /// </summary>
    [Fact]
    public async Task Csp_Report_Is_Refused_Past_Its_Own_Limit()
    {
        var client = AnonymousClient(NewClientAddress());
        var route = IEndpoint.TestURLFor<CspReportEndpoint>();

        for (var i = 0; i < RateLimitedApp.CspReportPermitLimit; i++)
        {
            using var report = new StringContent("""{"csp-report":{"effective-directive":"img-src"}}""", Encoding.UTF8, "application/csp-report");
            var answered = await client.PostAsync(route, report, TestContext.Current.CancellationToken);
            answered.StatusCode.Should().Be(HttpStatusCode.NoContent, "report {0} is within the csp-report limit", i + 1);
        }

        using var refusedReport = new StringContent("""{"csp-report":{}}""", Encoding.UTF8, "application/csp-report");
        var refused = await client.PostAsync(route, refusedReport, TestContext.Current.CancellationToken);
        var problem = await refused.Content.ReadFromJsonAsync<ProblemDetails>(TestContext.Current.CancellationToken);

        AssertTooManyRequests(refused, problem!);
    }

    /// <summary>
    /// Verifies that CSP reports stay inside the global limit, unlike the <c>public</c> reads: an address
    /// that has spent its global allowance is refused a report too.
    /// </summary>
    [Fact]
    public async Task Csp_Report_Is_Refused_Once_The_Global_Allowance_Is_Spent()
    {
        var client = AnonymousClient(NewClientAddress());
        for (var i = 0; i < RateLimitedApp.GlobalPermitLimit; i++)
        {
            await client.GETAsync<GetInfoEndpoint, ProblemDetails>();
        }

        using var report = new StringContent("""{"csp-report":{}}""", Encoding.UTF8, "application/csp-report");
        var refused = await client.PostAsync(IEndpoint.TestURLFor<CspReportEndpoint>(), report, TestContext.Current.CancellationToken);
        var problem = await refused.Content.ReadFromJsonAsync<ProblemDetails>(TestContext.Current.CancellationToken);

        AssertTooManyRequests(refused, problem!);
    }

    /// <summary>
    /// Verifies that the addresses the test host hands out fall in <c>/64</c> prefixes of their own, now that
    /// an IPv6 address is counted by its <c>/64</c> - else every anonymous test here would share one bucket.
    /// </summary>
    [Fact]
    public void Test_Client_Addresses_Have_Buckets_Of_Their_Own()
    {
        var keys = Enumerable.Range(0, 1000)
            .Select(_ => Backend.Middleware.RateLimitPartitionKey.AddressKey(Backend.Tests.Fakes.TestClientAddressStartupFilter.NewAddress()))
            .ToList();

        keys.Should().OnlyHaveUniqueItems();
    }

    private const string RefreshRoute = "api/account/refresh-token";

    private HttpClient AnonymousClient(string address)
        => FromAddress(App.CreateClient(new ClientOptions { HandleCookies = false }), address);

    private static TokenRequest UnknownAccount()
        => new() { Username = $"nobody{Guid.NewGuid():N}"[..30], Password = "Wrong#Password1" };

    private static string UnknownEmail() => $"nobody-{Guid.NewGuid():N}@example.com";

    private static FileUploadRequest UploadRequest()
    {
        var bytes = Encoding.UTF8.GetBytes("notes counted against the upload bucket");
        return new FileUploadRequest
        {
            File = new FormFile(new MemoryStream(bytes), 0, bytes.Length, "file", "notes.txt")
            {
                Headers = new HeaderDictionary(),
                ContentType = "text/plain"
            },
            AccountOwned = true
        };
    }

    private static void AssertTooManyRequests(HttpResponseMessage response, ProblemDetails problem)
    {
        response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        problem.Errors.Should().ContainSingle();
        problem.Errors.Single().Code.Should().Be(ErrorCodes.TooManyRequests.Value);
        response.Headers.TryGetValues("Retry-After", out var values).Should().BeTrue("the limiter knows when a permit frees up");
        int.TryParse(values!.Single(), out var seconds).Should().BeTrue();
        seconds.Should().BeInRange(1, RateLimitedApp.WindowMinutes * 60);
    }
}
