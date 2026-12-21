using Backend.Features.FileManagement.Core;
using Microsoft.AspNetCore.Http;

namespace Backend.Tests.Features.FileManagement.Core;

/// <summary>
/// How a file is typed and whether it is shown in place is the server's decision from the name's
/// extension: only raster images are inline, and an unknown extension is plain bytes.
/// </summary>
public class FileServingPolicyTests
{
    [Theory]
    [InlineData("photo.png", "image/png")]
    [InlineData("photo.JPG", "image/jpeg")]
    [InlineData("report.pdf", "application/pdf")]
    [InlineData("page.html", "text/html")]
    [InlineData("folder/data.csv", "text/csv")]
    [InlineData("README", FileServingPolicy.FallbackContentType)]
    [InlineData("blob.unknownext", FileServingPolicy.FallbackContentType)]
    public void ContentTypeOf_MapsTheExtension(string fileName, string expected)
    {
        FileServingPolicy.ContentTypeOf(fileName).Should().Be(expected);
    }

    [Theory]
    [InlineData("a.png", true)]
    [InlineData("a.jpg", true)]
    [InlineData("a.JPEG", true)]
    [InlineData("a.gif", true)]
    [InlineData("a.webp", true)]
    [InlineData("a.svg", false)]
    [InlineData("a.html", false)]
    [InlineData("a.pdf", false)]
    [InlineData("a.png.html", false)]
    [InlineData("png", false)]
    public void IsInline_OnlyForRasterImages(string fileName, bool expected)
    {
        FileServingPolicy.IsInline(fileName).Should().Be(expected);
    }

    [Theory]
    [InlineData("report.pdf", "report.pdf")]
    [InlineData("C:\\Users\\me\\résumé.pdf", "résumé.pdf")]
    [InlineData("folder/notes.txt", "notes.txt")]
    [InlineData("", "stored.pdf")]
    [InlineData("folder/", "stored.pdf")]
    [InlineData("evil\r\nSet-Cookie: a=b.pdf", "stored.pdf")]
    [InlineData("tab\tname.pdf", "stored.pdf")]
    [InlineData("nul\0.pdf", "stored.pdf")]
    public void DownloadNameOf_FallsBackToTheStoredNameForAnUnsafeOriginal(string originalFileName, string expected)
    {
        FileServingPolicy.DownloadNameOf("stored.pdf", originalFileName).Should().Be(expected);
    }

    [Fact]
    public void ApplyTo_OffersTheStoredNameForALineBreak()
    {
        var response = new DefaultHttpContext().Response;

        var contentType = FileServingPolicy.ApplyTo(response, "stored.pdf", "a\r\nb.pdf");

        contentType.Should().Be("application/pdf");
        var disposition = response.Headers.ContentDisposition.ToString();
        disposition.Should().StartWith("attachment").And.Contain("stored.pdf").And.NotContain("\r").And.NotContain("\n");
        response.Headers.XContentTypeOptions.ToString().Should().Be("nosniff");
        response.Headers.ContentSecurityPolicy.ToString().Should().Be(FileServingPolicy.ContentSecurityPolicy);
    }
}
