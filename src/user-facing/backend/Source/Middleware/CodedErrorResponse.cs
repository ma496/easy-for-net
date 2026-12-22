using Backend.Features.Localization.Core;

namespace Backend.Middleware;

/// <summary>
/// Writes a coded error response from middleware that runs ahead of FastEndpoints: the shape
/// <c>ExceptionProcessor</c> writes for every other hand-built error, with the message localized into the
/// request's culture.
/// </summary>
public static class CodedErrorResponse
{
    /// <summary>
    /// Writes the response, its message localized through <see cref="IErrorMessageLocalizer"/> (tenant
    /// and platform overrides included), and completes it.
    /// </summary>
    /// <param name="context">The request being answered.</param>
    /// <param name="localizer">Localizes the refusal into the request's culture.</param>
    /// <param name="statusCode">The status to answer with: 403, 429 or 503.</param>
    /// <param name="code">The error code the response carries.</param>
    /// <param name="cancellationToken">Token used to cancel the write.</param>
    public static async Task WriteAsync(HttpContext context, IErrorMessageLocalizer localizer, int statusCode, ErrorCode code, CancellationToken cancellationToken)
    {
        var (type, title) = Describe(statusCode);
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json";

        var reason = await localizer.LocalizeErrorAsync(
            context,
            code.Value,
            string.Empty,
            context.ResolveEnglishFallback(code),
            cancellationToken);

        await WriteBodyAsync(context, type, title, statusCode, code, reason, cancellationToken);
    }

    /// <summary>
    /// Writes the response with the message as shipped for the request's culture - no override, so no
    /// database read - and completes it. For a refusal answered for every request past a limit, where
    /// the cost of answering must not grow with the flood (<see cref="ErrorLocalization.ResolveShipped"/>).
    /// </summary>
    /// <param name="context">The request being answered.</param>
    /// <param name="statusCode">The status to answer with: 403, 429 or 503.</param>
    /// <param name="code">The error code the response carries.</param>
    /// <param name="cancellationToken">Token used to cancel the write.</param>
    public static async Task WriteShippedAsync(HttpContext context, int statusCode, ErrorCode code, CancellationToken cancellationToken)
    {
        var (type, title) = Describe(statusCode);
        var reason = context.ResolveShipped(code);

        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json";
        await WriteBodyAsync(context, type, title, statusCode, code, reason, cancellationToken);
    }

    private static (string Type, string Title) Describe(int statusCode)
        => statusCode switch
        {
            StatusCodes.Status403Forbidden => ("https://www.rfc-editor.org/rfc/rfc7231#section-6.5.3", "Forbidden"),
            StatusCodes.Status429TooManyRequests => ("https://www.rfc-editor.org/rfc/rfc6585#section-4", "Too Many Requests"),
            StatusCodes.Status503ServiceUnavailable => ("https://www.rfc-editor.org/rfc/rfc7231#section-6.6.4", "Service Unavailable"),
            _ => throw new ArgumentOutOfRangeException(nameof(statusCode), statusCode, "Only 403, 429 and 503 are written by middleware."),
        };

    private static Task WriteBodyAsync(HttpContext context, string type, string title, int statusCode, ErrorCode code, string reason, CancellationToken cancellationToken)
        => context.Response.WriteAsJsonAsync(new
        {
            type,
            title,
            status = statusCode,
            instance = context.Request.Path.Value,
            traceId = context.TraceIdentifier,
            errors = new[] { new { reason, code = code.Value } }
        }, cancellationToken: cancellationToken);
}
