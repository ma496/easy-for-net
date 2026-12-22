using Backend.Features.Security.Core;
using Backend.Middleware;

namespace Backend.Features.Security.Endpoints.Security;

/// <summary>
/// This endpoint that handles <c>POST /security/csp-report</c> (<c>/api/security/csp-report</c> from the
/// browser), where a browser sends the violations of the web app's Content-Security-Policy.
/// </summary>
/// <remarks>
/// <para>
/// Anonymous, since a browser sends a report with no credential of its own, and held to its own
/// <c>csp-report</c> rate-limit policy (30 a minute per address) inside the global limit: anybody can post
/// here, and what is posted is logged, so the limit is what keeps one address from flooding the log. For
/// the same reason only the first violation of a body is logged, at Warning, with a count of the rest;
/// its fields are sanitized by <see cref="CspReportReader"/> (no query string - a reset or confirm page
/// carries <c>?token=</c> - and no control or line-separator character). It stores nothing and answers 204.
/// </para>
/// <para>
/// The body is read here rather than bound: browsers send <c>application/csp-report</c> or
/// <c>application/reports+json</c>, which no JSON binder accepts. A body larger than
/// <see cref="MaximumBytes"/> is refused with 413 <c>payloadTooLarge</c> - from its <c>Content-Length</c>
/// before any of it is read, or, with no length declared, as soon as the read passes the limit. A body
/// that is not a report of either shape is answered 204 too and logged at Debug alone: the browser does
/// nothing with the answer, and a coded 400 would tell a prober nothing it needs.
/// </para>
/// </remarks>
sealed class CspReportEndpoint(ILogger<CspReportEndpoint> logger) : EndpointWithoutRequest
{
    /// <summary>The largest body accepted, in bytes. A real report is well under 2 KB.</summary>
    public const int MaximumBytes = 8 * 1024;

    public override void Configure()
    {
        Post("csp-report");
        Group<SecurityGroup>();
        // A browser may attach the visitor's cookie to a report and name an origin that is not this host's;
        // the endpoint reads no identity, so the cross-origin check has nothing to protect here.
        Options(x => x.RequireRateLimiting(RateLimitPolicies.CspReport).WithMetadata(new CrossOriginAllowed()));
        AllowAnonymous();
    }

    public override async Task HandleAsync(CancellationToken cancellationToken)
    {
        if (HttpContext.Request.ContentLength > MaximumBytes)
        {
            this.ThrowError(ErrorCodes.PayloadTooLarge, StatusCodes.Status413PayloadTooLarge);
        }

        var body = await ReadCappedAsync(HttpContext.Request.Body, cancellationToken);
        if (body is null)
        {
            this.ThrowError(ErrorCodes.PayloadTooLarge, StatusCodes.Status413PayloadTooLarge);
        }

        var violations = CspReportReader.Read(body.Value);
        if (violations is null)
        {
            logger.LogDebug("A Content-Security-Policy report that is not a report of either shape was ignored.");
        }
        else if (violations.Count > 0)
        {
            var violation = violations[0];
            logger.LogWarning(
                "Content-Security-Policy violation ({Disposition}): {Directive} blocked {BlockedUri} on {DocumentUri} at {SourceFile}:{LineNumber}; {MoreViolations} more in the same report.",
                violation.Disposition, violation.Directive, violation.BlockedUri, violation.DocumentUri, violation.SourceFile, violation.LineNumber,
                violations.Count - 1);
        }

        await Send.NoContentAsync(cancellationToken);
    }

    /// <summary>
    /// Reads the body, or <see langword="null"/> once it runs past <see cref="MaximumBytes"/> - reading at
    /// most one byte more than that, whatever the body's length.
    /// </summary>
    private static async Task<ReadOnlyMemory<byte>?> ReadCappedAsync(Stream body, CancellationToken cancellationToken)
    {
        var buffer = new byte[MaximumBytes + 1];
        var length = 0;
        int read;
        while (length < buffer.Length
               && (read = await body.ReadAsync(buffer.AsMemory(length), cancellationToken)) > 0)
        {
            length += read;
        }

        return length > MaximumBytes ? null : buffer.AsMemory(0, length);
    }
}
