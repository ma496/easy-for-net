using System.Collections.Frozen;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Net.Http.Headers;

namespace Backend.Features.FileManagement.Core;

/// <summary>
/// How a stored file is described and served, decided on the server from its file name's extension
/// alone - never from a content type a client supplied - so a file stored with a hostile type is
/// served safely however it got there.
/// </summary>
/// <remarks>
/// Only raster images (png, jpeg, gif, webp) are served inline; everything else is a download. Every
/// file response also carries <c>X-Content-Type-Options: nosniff</c> and a sandboxing
/// <c>Content-Security-Policy</c>, so content on the application's own origin can never run as a page.
/// </remarks>
[AllowOutside]
static class FileServingPolicy
{
    /// <summary>The content type of a file whose extension the server does not recognise.</summary>
    public const string FallbackContentType = "application/octet-stream";

    /// <summary>The policy every file response carries: no script, no plugin, no subresource.</summary>
    public const string ContentSecurityPolicy = "sandbox; default-src 'none'";

    private static readonly FileExtensionContentTypeProvider _contentTypes = new();

    private static readonly FrozenSet<string> _inlineExtensions =
        FrozenSet.Create(StringComparer.OrdinalIgnoreCase, ".png", ".jpg", ".jpeg", ".gif", ".webp");

    /// <summary>
    /// The content type the server assigns to a file name, from its extension.
    /// </summary>
    /// <param name="fileName">A file name, or a path whose last segment is one.</param>
    /// <returns>The mapped type, or <see cref="FallbackContentType"/> for an unknown extension.</returns>
    public static string ContentTypeOf(string fileName)
        => _contentTypes.Mappings.TryGetValue(ExtensionOf(fileName), out var contentType)
            ? contentType
            : FallbackContentType;

    /// <summary>
    /// Whether a file of this name may be shown in place rather than downloaded.
    /// </summary>
    /// <param name="fileName">A file name, or a path whose last segment is one.</param>
    /// <returns><see langword="true"/> only for png, jpeg/jpg, gif and webp.</returns>
    public static bool IsInline(string fileName) => _inlineExtensions.Contains(ExtensionOf(fileName));

    /// <summary>
    /// Writes the serving headers for a stored file onto a response and returns the content type to
    /// stream it with.
    /// </summary>
    /// <param name="response">The response about to carry the file.</param>
    /// <param name="storedFileName">The stored name, whose extension decides type and disposition.</param>
    /// <param name="originalFileName">
    /// The name the file was uploaded under, offered to the browser. The stored name is offered instead
    /// when it is empty or holds a control character - a multipart <c>filename*</c> can decode CR/LF into
    /// it, and a header carrying one would be refused, failing the download.
    /// </param>
    /// <returns>The content type the server assigns to <paramref name="storedFileName"/>.</returns>
    public static string ApplyTo(HttpResponse response, string storedFileName, string originalFileName)
    {
        var disposition = new ContentDispositionHeaderValue(IsInline(storedFileName) ? "inline" : "attachment");
        // RFC 6266 / 5987: an ASCII filename= fallback beside the UTF-8 filename*= form
        disposition.SetHttpFileName(DownloadNameOf(storedFileName, originalFileName));

        response.Headers.ContentDisposition = disposition.ToString();
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.ContentSecurityPolicy = ContentSecurityPolicy;

        return ContentTypeOf(storedFileName);
    }

    /// <summary>
    /// The name a download is offered under: the last segment of the original name, or the stored name
    /// when that is empty or holds a control character.
    /// </summary>
    /// <param name="storedFileName">The stored name, always a safe bare file name.</param>
    /// <param name="originalFileName">The name the file was uploaded under, as the client sent it.</param>
    /// <returns>A name safe to put in a <c>Content-Disposition</c> header.</returns>
    internal static string DownloadNameOf(string storedFileName, string originalFileName)
    {
        var downloadName = LastSegment(originalFileName);
        return downloadName.Length == 0 || downloadName.Any(char.IsControl) ? storedFileName : downloadName;
    }

    private static string ExtensionOf(string fileName) => Path.GetExtension(LastSegment(fileName));

    // a separator of either kind ends a segment on every OS, as it does for stored names
    private static string LastSegment(string fileName) => fileName[(fileName.LastIndexOfAny(['/', '\\']) + 1)..];
}
