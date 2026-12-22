using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Backend.Features.Security.Core;

/// <summary>
/// One Content-Security-Policy violation a browser reported, every field already made safe to log:
/// a URL carries no query, fragment or user information, and no value holds a control character or
/// runs past its length cap.
/// </summary>
/// <param name="Directive">The directive that was violated (<c>script-src-elem</c>, …).</param>
/// <param name="BlockedUri">What was blocked: a URL, or a keyword such as <c>inline</c> or <c>eval</c>.</param>
/// <param name="DocumentUri">The page the violation happened on.</param>
/// <param name="SourceFile">The script the violation was raised from, when the browser names one.</param>
/// <param name="LineNumber">The line in <paramref name="SourceFile"/>, when the browser names one.</param>
/// <param name="Disposition"><c>report</c> for a report-only policy, <c>enforce</c> for an enforced one.</param>
sealed record CspViolation(
    string? Directive,
    string? BlockedUri,
    string? DocumentUri,
    string? SourceFile,
    int? LineNumber,
    string? Disposition);

/// <summary>
/// Reads the violation reports a browser posts for a Content-Security-Policy, in either shape browsers
/// send: the legacy <c>report-uri</c> body (<c>application/csp-report</c>, one
/// <c>{"csp-report": {...}}</c> object with kebab-case fields) and the Reporting API's
/// (<c>application/reports+json</c>, an array of <c>{"type": "csp-violation", "body": {...}}</c> with
/// camelCase fields).
/// </summary>
/// <remarks>
/// The body comes from anybody, so nothing read here is trusted: a field of the wrong JSON kind is
/// skipped, a report of another type is ignored, at most <see cref="MaximumReports"/> are taken from
/// one body, and every value is sanitized for a log line. A URL loses its query and fragment, since a
/// page reached from a reset or confirm link carries <c>?token=</c>, and its user information - whether
/// or not it parses as a URL.
/// </remarks>
static class CspReportReader
{
    /// <summary>The most violations read from one body; the rest are dropped.</summary>
    public const int MaximumReports = 20;

    /// <summary>The longest a logged value may be, in characters, before it is cut.</summary>
    public const int MaximumValueLength = 256;

    /// <summary>
    /// Reads the violations in <paramref name="body"/>, or <see langword="null"/> when it is not JSON of
    /// either shape.
    /// </summary>
    /// <param name="body">The raw request body.</param>
    /// <returns>The violations, possibly none; <see langword="null"/> for a body that cannot be read.</returns>
    public static IReadOnlyList<CspViolation>? Read(ReadOnlyMemory<byte> body)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 16 });
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var root = document.RootElement;
            switch (root.ValueKind)
            {
                case JsonValueKind.Object when root.TryGetProperty("csp-report", out var legacy) && legacy.ValueKind == JsonValueKind.Object:
                    return [FromLegacy(legacy)];
                case JsonValueKind.Object when IsCspViolation(root):
                    return [FromReportingApi(root.GetProperty("body"))];
                case JsonValueKind.Array:
                    return root.EnumerateArray()
                        .Where(IsCspViolation)
                        .Take(MaximumReports)
                        .Select(report => FromReportingApi(report.GetProperty("body")))
                        .ToList();
                default:
                    return null;
            }
        }
    }

    /// <summary>
    /// Makes a URL safe to log: its query, fragment and user information removed, then sanitized as text.
    /// A value that is not an absolute URL (<c>inline</c>, <c>eval</c>, <c>data</c>) is kept as text.
    /// </summary>
    /// <param name="value">The URL as the browser reported it.</param>
    /// <returns>The sanitized URL, or <see langword="null"/> when there is none.</returns>
    public static string? Url(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var end = value.IndexOfAny(['?', '#']);
        var withoutQuery = end >= 0 ? value[..end] : value;
        withoutQuery = Uri.TryCreate(withoutQuery, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host)
            ? uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped)
            : WithoutUserInfo(withoutQuery);

        return Text(withoutQuery);
    }

    /// <summary>
    /// Removes the user information (<c>user:password@</c>) from a URL that does not parse: everything in
    /// its authority - after <c>//</c>, before the next <c>/</c> - up to the last <c>@</c>.
    /// </summary>
    private static string WithoutUserInfo(string value)
    {
        var separator = value.IndexOf("//", StringComparison.Ordinal);
        if (separator < 0)
        {
            return value;
        }

        var authorityStart = separator + 2;
        var pathStart = value.IndexOf('/', authorityStart);
        var authorityEnd = pathStart < 0 ? value.Length : pathStart;
        var at = value.LastIndexOf('@', authorityEnd - 1, authorityEnd - authorityStart);
        return at < 0 ? value : value[..authorityStart] + value[(at + 1)..];
    }

    /// <summary>
    /// Makes a value safe to log: control, format and line- or paragraph-separator characters (U+2028 and
    /// U+2029 among them; a line break could forge a log line) removed, and cut to <see cref="MaximumValueLength"/> characters.
    /// </summary>
    /// <param name="value">The value as the browser reported it.</param>
    /// <returns>The sanitized value, or <see langword="null"/> when nothing is left.</returns>
    public static string? Text(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        var builder = new StringBuilder(Math.Min(value.Length, MaximumValueLength + 1));
        foreach (var character in value)
        {
            if (char.IsControl(character)
                || char.GetUnicodeCategory(character) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                continue;
            }

            if (builder.Length == MaximumValueLength)
            {
                builder.Append('…');
                break;
            }

            builder.Append(character);
        }

        var text = builder.ToString().Trim();
        return text.Length == 0 ? null : text;
    }

    private static bool IsCspViolation(JsonElement report)
        => report.ValueKind == JsonValueKind.Object
           && report.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String
           && type.ValueEquals("csp-violation")
           && report.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.Object;

    private static CspViolation FromLegacy(JsonElement report)
        => new(
            Text(StringOf(report, "effective-directive") ?? StringOf(report, "violated-directive")),
            Url(StringOf(report, "blocked-uri")),
            Url(StringOf(report, "document-uri")),
            Url(StringOf(report, "source-file")),
            IntegerOf(report, "line-number"),
            Text(StringOf(report, "disposition")));

    private static CspViolation FromReportingApi(JsonElement body)
        => new(
            Text(StringOf(body, "effectiveDirective")),
            Url(StringOf(body, "blockedURL")),
            Url(StringOf(body, "documentURL")),
            Url(StringOf(body, "sourceFile")),
            IntegerOf(body, "lineNumber"),
            Text(StringOf(body, "disposition")));

    private static string? StringOf(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? IntegerOf(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : null;
}
