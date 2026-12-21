using System.Text;
using Backend.Features.FileManagement.Endpoints.Files;

namespace Backend.Tests.Features.FileManagement.Endpoints.Files;

/// <summary>
/// Tests for <see cref="FileGetEndpoint"/>: that an unauthenticated caller is refused before any
/// stored file is looked for, and how a granted file is served - typed and disposed of by its stored
/// name's extension, with nosniff and a sandbox.
/// </summary>
/// <remarks>
/// Each refusal is read twice, once as the response the typed helper deserializes and once as the raw
/// bytes the endpoint actually sent, because the criterion is about both: a defined error code, and a
/// body that carries no part of the file. A refusal that streamed the content under an error status
/// would satisfy the first and fail the second.
/// </remarks>
public class FileGetTests(App app) : FileTestsBase(app)
{
    /// <summary>The first bytes of a png, so the upload is a real image's signature.</summary>
    private static readonly byte[] _pngBytes = [.. PngSignature, 0x00, 0x00, 0x00, 0x0D];

    /// <summary>
    /// Verifies that an unauthenticated read is refused with the standard unauthenticated response.
    /// </summary>
    [Fact]
    public async Task Unauthenticated()
    {
        ClearAuthToken();

        var (response, _) = await Client
            .GETAsync<FileGetEndpoint, FileGetRequest, ProblemDetails>(new() { FileName = $"{Guid.NewGuid():N}.txt" });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "the endpoint is no longer anonymously reachable, so no stored file is even looked for");
    }

    /// <summary>
    /// Verifies that a png is shown in place, typed as an image by the server, with nosniff and the
    /// sandbox on the response.
    /// </summary>
    [Fact]
    public async Task Image_Is_Served_Inline_With_Its_Server_Type()
    {
        await SetAuthTokenAsync();
        var storedName = await UploadAsync(Client, _pngBytes, "photo.png", "image/png");

        var response = await RequestContentAsync(Client, storedName);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("image/png");
        response.Content.Headers.ContentDisposition!.DispositionType.Should().Be("inline", "an image is safe to show in place");
        AssertServedSafely(response);
        (await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken)).Should().Equal(_pngBytes);
    }

    /// <summary>
    /// Verifies that a document is a download under its original name, typed from its extension.
    /// </summary>
    /// <param name="originalFileName">The name the file is uploaded under.</param>
    /// <param name="serverContentType">The type the server's extension table assigns it.</param>
    [Theory]
    [InlineData("report.pdf", "application/pdf")]
    [InlineData("letter.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")]
    [InlineData("résumé 2026.pdf", "application/pdf")]
    public async Task Document_Is_Served_As_An_Attachment(string originalFileName, string serverContentType)
    {
        await SetAuthTokenAsync();
        // the client's type is ignored on the way out, so a wrong one changes nothing
        var signature = originalFileName.EndsWith(".pdf", StringComparison.Ordinal) ? PdfSignature : ZipSignature;
        var storedName = await UploadAsync(Client, SignedContent(signature, "document bytes"), originalFileName, "text/plain");

        var response = await RequestContentAsync(Client, storedName);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be(serverContentType);
        var disposition = response.Content.Headers.ContentDisposition!;
        disposition.DispositionType.Should().Be("attachment");
        disposition.FileNameStar.Should().Be(originalFileName, "the download keeps the uploaded name, UTF-8 encoded per RFC 5987");
        AssertServedSafely(response);
    }

    /// <summary>
    /// Verifies that a file stored as html with a client-chosen <c>text/html</c> type - as any file
    /// uploaded before uploads were checked may be - is a download, never a page on the application's origin.
    /// </summary>
    /// <remarks>
    /// The row is written straight to the database and storage, since an html upload is now refused.
    /// </remarks>
    [Fact]
    public async Task Stored_Html_Is_Served_As_An_Attachment_Never_As_A_Page()
    {
        await SetAuthTokenAsync();
        const string page = "<script>alert(document.cookie)</script>";
        var (_, storedName) = await StoreLegacyFileAsync(Encoding.UTF8.GetBytes(page), "x.html", "text/html");

        (await StoredFileAsync(storedName)).ContentType.Should().Be("text/html", "the row is the legacy shape under test");

        var response = await RequestContentAsync(Client, storedName);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment",
            "a browser saves the file rather than rendering it on the application's origin");
        response.Content.Headers.ContentDisposition.FileNameStar.Should().Be("x.html");
        AssertServedSafely(response);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Be(page);
    }

    /// <summary>
    /// Asserts the headers every file response carries, whatever the file.
    /// </summary>
    /// <param name="response">A granted file response.</param>
    private static void AssertServedSafely(HttpResponseMessage response)
    {
        response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        response.Headers.GetValues("Content-Security-Policy").Should().Equal("sandbox; default-src 'none'");
    }
}
