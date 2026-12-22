using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Net.Http.Headers;

namespace Backend.Middleware;

/// <summary>
/// Answers a request the rate limiter refused: 429 <c>tooManyRequests</c> in the shape every coded
/// error has (<see cref="CodedErrorResponse"/>), in the request's culture, with <c>Retry-After</c> when
/// the limiter knows when a permit frees up.
/// </summary>
/// <remarks>
/// <para>
/// A refusal is answered for every request past a limit, a flood included, so it does no database
/// work: the reason is the text shipped for the request's culture
/// (<see cref="CodedErrorResponse.WriteShippedAsync"/>), never a tenant's or the platform's override,
/// which would cost a query for every refused request.
/// </para>
/// <para>
/// The reason names no wait: the figure goes in <c>Retry-After</c> alone, so the web app can count it
/// down itself rather than show a number that is stale the moment it renders. Should writing the body
/// fail, the answer is still a bare 429 (with <c>Retry-After</c>), never a 500.
/// </para>
/// </remarks>
public static class RateLimitRejection
{
    /// <summary>
    /// The limiter's <c>OnRejected</c> callback: sets <c>Retry-After</c> from the refused lease and
    /// writes the coded body.
    /// </summary>
    /// <param name="context">What the limiter refused: the request and the lease it could not grant.</param>
    /// <param name="cancellationToken">Token used to cancel the write.</param>
    public static ValueTask OnRejectedAsync(OnRejectedContext context, CancellationToken cancellationToken)
        => new(WriteAsync(context.HttpContext, context.Lease, cancellationToken));

    /// <summary>
    /// Answers <paramref name="httpContext"/> with the refusal for <paramref name="lease"/>: for a limit
    /// checked outside the limiter middleware, which must answer exactly as the middleware does (see
    /// <see cref="RefuseAsync"/>, which callers inside FastEndpoints use).
    /// </summary>
    /// <param name="httpContext">The refused request.</param>
    /// <param name="lease">The lease the limiter could not grant.</param>
    /// <param name="cancellationToken">Token used to cancel the write.</param>
    public static async Task WriteAsync(HttpContext httpContext, RateLimitLease lease, CancellationToken cancellationToken)
    {
        httpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        if (lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            httpContext.Response.Headers[HeaderNames.RetryAfter] = RetryAfterSeconds(retryAfter).ToString(CultureInfo.InvariantCulture);
        }

        try
        {
            await CodedErrorResponse.WriteShippedAsync(httpContext, StatusCodes.Status429TooManyRequests, ErrorCodes.TooManyRequests, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            httpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger(typeof(RateLimitRejection))
                .LogWarning(exception, "The 429 body could not be written; answering a bare 429 instead.");

            if (!httpContext.Response.HasStarted)
            {
                httpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                httpContext.Response.ContentType = null;
            }
        }
    }

    /// <summary>
    /// Refuses a request from inside FastEndpoints - a pre-processor or a handler - for a limit checked
    /// outside the limiter middleware: writes the refusal (<see cref="WriteAsync"/>) and marks the response
    /// started whatever the write did, so FastEndpoints runs no handler after a pre-processor and sends
    /// nothing more after a handler.
    /// </summary>
    /// <param name="httpContext">The refused request.</param>
    /// <param name="lease">The lease the limiter could not grant.</param>
    /// <param name="cancellationToken">Token used to cancel the write.</param>
    public static async Task RefuseAsync(HttpContext httpContext, RateLimitLease lease, CancellationToken cancellationToken)
    {
        try
        {
            await WriteAsync(httpContext, lease, cancellationToken);
        }
        finally
        {
            httpContext.MarkResponseStart();
        }
    }

    /// <summary>
    /// The <c>Retry-After</c> value for a wait: whole seconds, rounded up so a client that waits that
    /// long is never early, and never less than one.
    /// </summary>
    /// <param name="retryAfter">How long the limiter says to wait.</param>
    /// <returns>The number of seconds to send.</returns>
    public static int RetryAfterSeconds(TimeSpan retryAfter)
        => (int)Math.Max(1, Math.Min(int.MaxValue, Math.Ceiling(retryAfter.TotalSeconds)));
}
