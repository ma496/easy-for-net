using System.Collections.Frozen;

namespace Backend.Features.FileManagement.Core;

/// <summary>
/// Which file types an upload may be: the extensions no setting can ever allow, the default list
/// <see cref="FileManagementSettings.AllowedExtensions"/> starts from, the shape an allowed extension
/// must have, and the leading bytes a file of a type with a known signature must begin with.
/// </summary>
/// <remarks>
/// An extension here is always lowercase and carries no dot (<c>png</c>, never <c>.PNG</c>). An
/// uploaded file's own extension is normalized to that form before it is compared; a stored setting
/// must already be in it, since its validator refuses anything else.
/// </remarks>
static class FileTypePolicy
{
    /// <summary>The longest extension a setting may list, and a stored name keeps.</summary>
    public const int MaxExtensionLength = 16;

    /// <summary>
    /// How many leading bytes are read to check a signature - enough for the longest one checked
    /// (<c>RIFF????WEBP</c>).
    /// </summary>
    public const int SignatureLength = 12;

    /// <summary>
    /// Extensions no setting can allow: a browser renders or runs them as a page, a script or a
    /// stylesheet (so stored content could act on the site's origin), or the operating system runs them
    /// as a program. The validator refuses a setting listing one, and an upload is refused for one even
    /// if a stored value lists it anyway.
    /// </summary>
    public static readonly FrozenSet<string> DeniedExtensions = FrozenSet.Create(
        StringComparer.Ordinal,
        "html", "htm", "xhtml", "shtml", "svg", "svgz", "xml", "xsl", "js", "mjs", "css", "swf",
        "xht", "xhtm", "shtm", "mht", "mhtml", "xslt", "cjs",
        "exe", "dll", "bat", "cmd", "ps1", "sh", "msi", "jar", "php", "phtml", "asp", "aspx",
        "com", "scr", "pif", "hta", "vbs", "vbe", "jse", "wsf", "wsh", "lnk", "reg", "cpl", "msp");

    /// <summary>The extensions an upload may have when neither the platform nor the tenant has said otherwise.</summary>
    public static readonly IReadOnlyList<string> DefaultAllowedExtensions =
        ["png", "jpg", "jpeg", "gif", "webp", "pdf", "txt", "csv", "docx", "xlsx", "pptx", "zip"];

    private static readonly byte[] _png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] _jpeg = [0xFF, 0xD8, 0xFF];
    private static readonly byte[] _gif87 = "GIF87a"u8.ToArray();
    private static readonly byte[] _gif89 = "GIF89a"u8.ToArray();
    private static readonly byte[] _riff = "RIFF"u8.ToArray();
    private static readonly byte[] _webp = "WEBP"u8.ToArray();
    private static readonly byte[] _pdf = "%PDF-"u8.ToArray();
    private static readonly byte[] _zipLocalHeader = [0x50, 0x4B, 0x03, 0x04];
    private static readonly byte[] _zipEmptyArchive = [0x50, 0x4B, 0x05, 0x06];

    /// <summary>
    /// Whether <paramref name="extension"/> has the shape a setting may list: 1 to
    /// <see cref="MaxExtensionLength"/> lowercase ASCII letters or digits, with no dot.
    /// </summary>
    /// <param name="extension">The entry to check.</param>
    /// <returns><see langword="true"/> for a well-formed extension.</returns>
    public static bool IsWellFormed(string? extension)
        => extension is { Length: > 0 and <= MaxExtensionLength } && extension.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c));

    /// <summary>
    /// Whether a file of <paramref name="extension"/> may be uploaded under <paramref name="allowedExtensions"/>:
    /// it has an extension, it is not denied, and the list names it.
    /// </summary>
    /// <param name="extension">The upload's extension, lowercase with no dot, empty when it has none.</param>
    /// <param name="allowedExtensions">The resolved allowed list.</param>
    /// <returns><see langword="true"/> when the type is allowed.</returns>
    public static bool IsAllowed(string extension, IEnumerable<string> allowedExtensions)
        => extension.Length > 0
           && !DeniedExtensions.Contains(extension)
           && allowedExtensions.Contains(extension, StringComparer.Ordinal);

    /// <summary>
    /// Whether <paramref name="header"/>, a file's first bytes, matches the signature its extension
    /// promises. A type with no known signature (text, csv, …) matches whatever it holds.
    /// </summary>
    /// <param name="extension">The upload's normalized extension.</param>
    /// <param name="header">Up to <see cref="SignatureLength"/> of the file's leading bytes.</param>
    /// <returns><see langword="false"/> when the type has a signature and the bytes do not carry it.</returns>
    public static bool MatchesSignature(string extension, ReadOnlySpan<byte> header) => extension switch
    {
        "png" => header.StartsWith(_png),
        "jpg" or "jpeg" => header.StartsWith(_jpeg),
        "gif" => header.StartsWith(_gif87) || header.StartsWith(_gif89),
        "webp" => header.Length >= SignatureLength && header.StartsWith(_riff) && header[8..12].SequenceEqual(_webp),
        "pdf" => header.StartsWith(_pdf),
        // docx, xlsx and pptx are zip packages; an empty archive is only its end record
        "zip" or "docx" or "xlsx" or "pptx" => header.StartsWith(_zipLocalHeader) || header.StartsWith(_zipEmptyArchive),
        _ => true
    };
}
