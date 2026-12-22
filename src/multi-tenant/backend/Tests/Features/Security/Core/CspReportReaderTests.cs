using System.Text;
using Backend.Features.Security.Core;

namespace Backend.Tests.Features.Security.Core;

/// <summary>
/// Tests for <see cref="CspReportReader"/>: both report shapes are read, other reports and bodies are
/// ignored, and every value is made safe to log - no query string, no control character, no runaway length.
/// </summary>
public class CspReportReaderTests
{
    [Fact]
    public void Legacy_Report_Is_Read_Without_The_Query()
    {
        var violations = Read("""
            {"csp-report":{"document-uri":"https://user:pw@app.example.com/en/reset-password?token=secret#x",
            "violated-directive":"script-src-elem","effective-directive":"script-src-elem","disposition":"report",
            "blocked-uri":"inline","line-number":12,"source-file":"https://app.example.com/en?token=secret"}}
            """);

        violations.Should().ContainSingle().Which.Should().Be(new CspViolation(
            "script-src-elem", "inline", "https://app.example.com/en/reset-password", "https://app.example.com/en", 12, "report"));
    }

    [Fact]
    public void Legacy_Report_Falls_Back_To_The_Violated_Directive()
    {
        var violations = Read("""{"csp-report":{"violated-directive":"style-src"}}""");

        violations.Should().ContainSingle().Which.Directive.Should().Be("style-src");
    }

    [Fact]
    public void Reporting_Api_Reports_Are_Read_And_Other_Types_Ignored()
    {
        var violations = Read("""
            [{"type":"csp-violation","body":{"documentURL":"https://app.example.com/en?token=t","effectiveDirective":"img-src",
              "blockedURL":"https://images.example.net/a.png?sig=1","disposition":"report","sourceFile":"https://app.example.com/a.js","lineNumber":3}},
             {"type":"deprecation","body":{"id":"x"}},
             {"type":"csp-violation","body":"not an object"},
             42]
            """);

        violations.Should().ContainSingle().Which.Should().Be(new CspViolation(
            "img-src", "https://images.example.net/a.png", "https://app.example.com/en", "https://app.example.com/a.js", 3, "report"));
    }

    [Fact]
    public void A_Single_Reporting_Api_Report_Is_Read()
    {
        var violations = Read("""{"type":"csp-violation","body":{"effectiveDirective":"font-src"}}""");

        violations.Should().ContainSingle().Which.Directive.Should().Be("font-src");
    }

    [Fact]
    public void At_Most_The_Maximum_Reports_Are_Read()
    {
        var one = """{"type":"csp-violation","body":{"effectiveDirective":"img-src"}}""";
        var violations = Read("[" + string.Join(',', Enumerable.Repeat(one, CspReportReader.MaximumReports + 5)) + "]");

        violations.Should().HaveCount(CspReportReader.MaximumReports);
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("")]
    [InlineData("\"text\"")]
    [InlineData("{\"csp-report\":\"text\"}")]
    [InlineData("{\"other\":{}}")]
    public void Unreadable_Body_Is_Null(string body)
    {
        Read(body).Should().BeNull();
    }

    [Fact]
    public void Fields_Of_The_Wrong_Kind_Are_Skipped()
    {
        var violations = Read("""{"csp-report":{"effective-directive":5,"blocked-uri":{},"line-number":"12","document-uri":null}}""");

        violations.Should().ContainSingle().Which.Should().Be(new CspViolation(null, null, null, null, null, null));
    }

    [Fact]
    public void Text_Loses_Control_Characters_And_Is_Capped()
    {
        CspReportReader.Text("script-src\r\nFAKE LOG LINE\u0000").Should().Be("script-srcFAKE LOG LINE");
        CspReportReader.Text(new string('a', 1000)).Should().HaveLength(CspReportReader.MaximumValueLength + 1).And.EndWith("…");
        CspReportReader.Text("\r\n").Should().BeNull();
    }

    [Fact]
    public void Text_Loses_Line_And_Paragraph_Separators()
    {
        CspReportReader.Text("img-src\u2028FAKE\u2029LINE").Should().Be("img-srcFAKELINE");
        CspReportReader.Text("\u2028\u2029").Should().BeNull();
    }

    [Theory]
    [InlineData("https://app.example.com/en/confirm-email?token=abc", "https://app.example.com/en/confirm-email")]
    [InlineData("https://app.example.com/en#token=abc", "https://app.example.com/en")]
    [InlineData("https://u:p@app.example.com:8443/x", "https://app.example.com:8443/x")]
    [InlineData("inline", "inline")]
    [InlineData("data", "data")]
    [InlineData("/relative/path?token=abc", "/relative/path")]
    [InlineData("", null)]
    [InlineData("https://user:pw@exa mple.com/x?token=abc", "https://exa mple.com/x")]
    [InlineData("https://us@er:pw@bad host:99999/a/b#frag", "https://bad host:99999/a/b")]
    [InlineData("//user:pw@cdn.example.com/a.js", "//cdn.example.com/a.js")]
    [InlineData("https://user:pw@bad host", "https://bad host")]
    [InlineData("https://bad host/path@x", "https://bad host/path@x")]
    public void Url_Loses_Query_Fragment_And_User_Information(string value, string? expected)
    {
        CspReportReader.Url(value).Should().Be(expected);
    }

    private static IReadOnlyList<CspViolation>? Read(string body) => CspReportReader.Read(Encoding.UTF8.GetBytes(body));
}
