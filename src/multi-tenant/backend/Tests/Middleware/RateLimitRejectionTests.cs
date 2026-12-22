using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Backend.Features.Identity.Endpoints.Account;
using Backend.Features.Localization.Core;
using Backend.Middleware;
using Backend.Tests.Fakes;

namespace Backend.Tests.Middleware;

/// <summary>
/// Tests how the API answers a request the rate limiter refused: 429 with the coded, localized
/// ProblemDetails every other coded error has, and <c>Retry-After</c>.
/// </summary>
public class RateLimitRejectionTests(RateLimitedApp app) : RateLimitedAppTestsBase(app)
{
    private const string EnglishReason = "Too many requests. Please wait a moment and try again.";

    /// <summary>
    /// Verifies that a signed-in caller past the global limit is refused with 429 <c>tooManyRequests</c>,
    /// a reason in the culture the request asked for and a whole number of seconds to wait.
    /// </summary>
    [Fact]
    public async Task Global_Limit_Answers_Coded_Too_Many_Requests()
    {
        await SignInAsNewAccountAsync();

        for (var i = 0; i < RateLimitedApp.GlobalPermitLimit; i++)
        {
            var (allowed, _) = await Client.GETAsync<GetInfoEndpoint, UserGetInfoResponse>();
            allowed.StatusCode.Should().Be(HttpStatusCode.OK, "request {0} is within the limit", i + 1);
        }

        var (refused, problem) = await Client.GETAsync<GetInfoEndpoint, ProblemDetails>();

        refused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        problem.Status.Should().Be(429);
        var body = await refused.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        body.GetProperty("title").GetString().Should().Be("Too Many Requests");
        body.GetProperty("type").GetString().Should().Be("https://www.rfc-editor.org/rfc/rfc6585#section-4");
        problem.Errors.Should().ContainSingle();
        problem.Errors.Single().Code.Should().Be(ErrorCodes.TooManyRequests.Value);
        problem.Errors.Single().Reason.Should().Be(EnglishReason);
        AssertRetryAfter(refused);

        Client.DefaultRequestHeaders.AcceptLanguage.Add(new StringWithQualityHeaderValue("fr"));
        var (refusedInFrench, frenchProblem) = await Client.GETAsync<GetInfoEndpoint, ProblemDetails>();

        refusedInFrench.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        frenchProblem.Errors.Single().Code.Should().Be(ErrorCodes.TooManyRequests.Value);
        frenchProblem.Errors.Single().Reason.Should().Be(FrenchReason());
        AssertRetryAfter(refusedInFrench);
    }

    /// <summary>
    /// Verifies that anonymous requests are counted by the address they come from: one address past
    /// the limit is refused while another is still answered.
    /// </summary>
    [Fact]
    public async Task Anonymous_Callers_Are_Counted_By_Address()
    {
        var exhausted = FromAddress(App.CreateClient(new ClientOptions { HandleCookies = false }), NewClientAddress());
        var other = FromAddress(App.CreateClient(new ClientOptions { HandleCookies = false }), NewClientAddress());

        for (var i = 0; i < RateLimitedApp.GlobalPermitLimit; i++)
        {
            var (allowed, _) = await exhausted.GETAsync<GetInfoEndpoint, ProblemDetails>();
            allowed.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "request {0} is within the limit", i + 1);
        }

        var (refused, problem) = await exhausted.GETAsync<GetInfoEndpoint, ProblemDetails>();
        refused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        problem.Errors.Single().Code.Should().Be(ErrorCodes.TooManyRequests.Value);

        var (stillAnswered, _) = await other.GETAsync<GetInfoEndpoint, ProblemDetails>();
        stillAnswered.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    /// <summary>
    /// Verifies that answering a refusal sends no command to the database, so a flood past the limit
    /// costs the database nothing: the reason is the shipped text for the request's culture, never an
    /// override read per request.
    /// </summary>
    [Fact]
    public async Task Refusals_Do_No_Database_Work()
    {
        var client = FromAddress(App.CreateClient(new ClientOptions { HandleCookies = false }), NewClientAddress());
        client.DefaultRequestHeaders.AcceptLanguage.Add(new StringWithQualityHeaderValue("fr"));
        for (var i = 0; i < RateLimitedApp.GlobalPermitLimit; i++)
        {
            await client.GETAsync<GetInfoEndpoint, ProblemDetails>();
        }

        var counter = Service<DbCommandCounter>();
        var beforeSignIn = counter.Count;
        await SignInAsNewAccountAsync();
        counter.Count.Should().BeGreaterThan(beforeSignIn, "the counter sees this host's commands");

        var commandsBefore = counter.Count;

        for (var i = 0; i < 10; i++)
        {
            var (refused, problem) = await client.GETAsync<GetInfoEndpoint, ProblemDetails>();
            refused.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
            problem.Errors.Single().Code.Should().Be(ErrorCodes.TooManyRequests.Value);
            problem.Errors.Single().Reason.Should().Be(FrenchReason());
        }

        counter.Count.Should().Be(commandsBefore, "a refused request must not reach the database");
    }

    /// <summary>
    /// Verifies that the wait is sent in whole seconds, rounded up and never below one.
    /// </summary>
    [Theory]
    [InlineData(0, 1)]
    [InlineData(200, 1)]
    [InlineData(1000, 1)]
    [InlineData(1001, 2)]
    [InlineData(59_500, 60)]
    public void Retry_After_Is_Whole_Seconds_Rounded_Up(int milliseconds, int expectedSeconds)
    {
        RateLimitRejection.RetryAfterSeconds(TimeSpan.FromMilliseconds(milliseconds)).Should().Be(expectedSeconds);
    }

    /// <summary>
    /// The reason a caller asking for French is given: the shipped French text, or the English one in a
    /// project generated with <c>-m false</c>, which ships English only.
    /// </summary>
    private string FrenchReason()
    {
        var resources = Service<ILocalizationResourceStore>().GetResources("fr");
        if (resources is null)
        {
            return EnglishReason;
        }

        var reason = resources["error.server.tooManyRequests"];
        reason.Should().NotBeNullOrWhiteSpace().And.NotBe(EnglishReason);
        return reason;
    }

    private static void AssertRetryAfter(HttpResponseMessage response)
    {
        response.Headers.TryGetValues("Retry-After", out var values).Should().BeTrue("the limiter knows when a permit frees up");
        int.TryParse(values!.Single(), out var seconds).Should().BeTrue();
        seconds.Should().BeInRange(1, RateLimitedApp.WindowMinutes * 60);
    }
}
