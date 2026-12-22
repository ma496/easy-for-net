using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Backend.Features.Security.Endpoints.Security;

namespace Backend.Tests.Features.Security.Endpoints.Security;

/// <summary>
/// Tests for the <see cref="CspReportEndpoint"/>: it takes a violation report anonymously in either shape
/// a browser sends, answers 204 to a body it cannot read, and refuses an oversized body with 413.
/// </summary>
/// <remarks>
/// The body is posted raw: a browser sends <c>application/csp-report</c> or
/// <c>application/reports+json</c>, which the typed client cannot produce.
/// </remarks>
public class CspReportTests(App app) : AppTestsBase(app)
{
    private const string LegacyReport = """
        {"csp-report":{"document-uri":"https://app.example.com/en/reset-password?token=secret","referrer":"",
        "violated-directive":"script-src-elem","effective-directive":"script-src-elem",
        "original-policy":"default-src 'self'; report-uri /api/security/csp-report","disposition":"report",
        "blocked-uri":"inline","line-number":12,"source-file":"https://app.example.com/en","status-code":200}}
        """;

    private const string ReportingApiReports = """
        [{"type":"csp-violation","age":10,"url":"https://app.example.com/en","user_agent":"test",
          "body":{"documentURL":"https://app.example.com/en","effectiveDirective":"img-src",
                  "blockedURL":"https://images.example.net/a.png?sig=1","disposition":"report",
                  "originalPolicy":"img-src 'self'","sourceFile":"https://app.example.com/_next/a.js","lineNumber":3,"statusCode":200}},
         {"type":"deprecation","age":10,"url":"https://app.example.com/en","body":{"id":"x"}}]
        """;

    [Theory]
    [InlineData("application/csp-report")]
    [InlineData("application/json")]
    public async Task Legacy_Report_Is_Accepted(string contentType)
    {
        var response = await PostAsync(Content(LegacyReport, contentType));

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Reporting_Api_Reports_Are_Accepted()
    {
        var response = await PostAsync(Content(ReportingApiReports, "application/reports+json"));

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Report_From_A_Signed_In_Caller_Is_Accepted()
    {
        await SetAuthTokenAsync();

        var response = await PostAsync(Content(LegacyReport, "application/csp-report"));

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Theory]
    [InlineData("{not json", "application/csp-report")]
    [InlineData("\"a string\"", "application/csp-report")]
    [InlineData("{\"something\":1}", "application/json")]
    [InlineData("", "application/csp-report")]
    [InlineData("plain text", "text/plain")]
    public async Task Unreadable_Body_Is_Answered_No_Content(string body, string contentType)
    {
        var response = await PostAsync(Content(body, contentType));

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Oversized_Body_Is_Refused_By_Its_Length()
    {
        var oversized = Content(Padded(CspReportEndpoint.MaximumBytes + 1), "application/csp-report");
        oversized.Headers.ContentLength.Should().BeGreaterThan(CspReportEndpoint.MaximumBytes);

        var response = await PostAsync(oversized);

        await AssertPayloadTooLargeAsync(response);
    }

    [Fact]
    public async Task Oversized_Body_With_No_Declared_Length_Is_Refused()
    {
        var bytes = Encoding.UTF8.GetBytes(Padded(CspReportEndpoint.MaximumBytes * 2));
        var unsized = new UnsizedContent(bytes);
        unsized.Headers.ContentType = new MediaTypeHeaderValue("application/reports+json");

        var response = await PostAsync(unsized);

        await AssertPayloadTooLargeAsync(response);
    }

    [Fact]
    public async Task Body_At_The_Limit_Is_Accepted()
    {
        var atLimit = Content(Padded(CspReportEndpoint.MaximumBytes), "application/csp-report");
        atLimit.Headers.ContentLength.Should().Be(CspReportEndpoint.MaximumBytes);

        var response = await PostAsync(atLimit);

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    private Task<HttpResponseMessage> PostAsync(HttpContent content)
        => Client.PostAsync(IEndpoint.TestURLFor<CspReportEndpoint>(), content, TestContext.Current.CancellationToken);

    private static ByteArrayContent Content(string body, string contentType)
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return content;
    }

    /// <summary>A legacy report padded with a long field to exactly <paramref name="length"/> bytes.</summary>
    private static string Padded(int length)
    {
        const string prefix = "{\"csp-report\":{\"effective-directive\":\"img-src\",\"script-sample\":\"";
        const string suffix = "\"}}";
        return prefix + new string('a', length - prefix.Length - suffix.Length) + suffix;
    }

    private static async Task AssertPayloadTooLargeAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(TestContext.Current.CancellationToken);
        problem!.Errors.Select(e => e.Code).Should().Equal(ErrorCodes.PayloadTooLarge.Value);
    }

    /// <summary>A body that declares no length, so it is sent chunked, as a stream of unknown size is.</summary>
    private sealed class UnsizedContent(byte[] bytes) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => stream.WriteAsync(bytes).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
