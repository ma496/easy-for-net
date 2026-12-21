using System.Text.Json.Nodes;
using Backend.Features.FileManagement.Core;
using Backend.Features.FileManagement.Core.Entities;
using Backend.Features.FileManagement.Endpoints.Files;
using Backend.Features.Seo.Endpoints.Seo;
using Microsoft.AspNetCore.Http;

namespace Backend.Tests.Features.Seo;

/// <summary>
/// Tests for <see cref="SeoImageEndpoint"/>: a stored file is served to anyone only while a page or the
/// <c>Seo</c> setting names it as a preview image, and is otherwise answered as missing.
/// </summary>
public class SeoImageTests(App app) : SeoTestsBase(app)
{
    /// <summary>A png's signature followed by a little text, so the upload passes the signature check.</summary>
    private static readonly byte[] _imageBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. "image bytes"u8.ToArray()];

    [Fact]
    public async Task Serves_An_Image_A_Page_Names()
    {
        var fileId = await UploadAsync();
        await CreatePageAsync(new() { Path = NewPath(), OgImageFileId = fileId });

        var response = await AnonymousClient().GetAsync($"api/seo/images/{fileId:D}", TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.Public.Should().BeTrue();
        response.Content.Headers.ContentType!.MediaType.Should().Be("image/png");
        response.Content.Headers.ContentDisposition!.DispositionType.Should().Be("inline");
        response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        response.Headers.GetValues("Content-Security-Policy").Should().Equal("sandbox; default-src 'none'");
        (await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken)).Should().Equal(_imageBytes);
    }

    [Fact]
    public async Task Serves_A_Named_Non_Image_As_An_Attachment()
    {
        // an html upload is refused now, so the row is one stored before uploads were checked
        var fileId = await StoreLegacyFileAsync("<script>alert(1)</script>"u8.ToArray(), "preview.html", "text/html");
        await CreatePageAsync(new() { Path = NewPath(), OgImageFileId = fileId });

        var response = await AnonymousClient().GetAsync($"api/seo/images/{fileId:D}", TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment",
            "an anonymous address on the application's origin never renders a stored page");
        response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        response.Headers.GetValues("Content-Security-Policy").Should().Equal("sandbox; default-src 'none'");
    }

    [Fact]
    public async Task Serves_The_Default_Image()
    {
        var fileId = await UploadAsync();
        await SetSeoAsync(new JsonObject { ["defaultOgImageFileId"] = fileId.ToString() });

        var response = await AnonymousClient().GetAsync($"api/seo/images/{fileId:D}", TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Refuses_A_Stored_File_No_Page_Names()
    {
        var fileId = await UploadAsync();

        var response = await AnonymousClient().GetAsync($"api/seo/images/{fileId:D}", TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound, "the endpoint is no way to read the application's files");
    }

    [Fact]
    public async Task Refuses_An_Image_Whose_Page_Was_Deleted()
    {
        var fileId = await UploadAsync();
        var page = await CreatePageAsync(new() { Path = NewPath(), OgImageFileId = fileId });
        var admin = await AdminClientAsync();
        (await admin.DELETEAsync<Backend.Features.Seo.Endpoints.Pages.SeoPageDeleteEndpoint, Backend.Features.Seo.Endpoints.Pages.SeoPageDeleteRequest, Backend.Features.Seo.Endpoints.Pages.SeoPageDeleteResponse>(
                new() { Id = page.Id }))
            .Response.StatusCode.Should().Be(HttpStatusCode.OK);

        var response = await AnonymousClient().GetAsync($"api/seo/images/{fileId:D}", TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Answers_404_For_A_File_That_Does_Not_Exist_Even_When_Named()
    {
        var fileId = Guid.NewGuid();
        await CreatePageAsync(new() { Path = NewPath(), OgImageFileId = fileId });

        var response = await AnonymousClient().GetAsync($"api/seo/images/{fileId:D}", TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    /// <summary>Uploads a png as the administrator and returns its identifier.</summary>
    private async Task<Guid> UploadAsync()
    {
        var request = new FileUploadRequest
        {
            File = new FormFile(new MemoryStream(_imageBytes), 0, _imageBytes.Length, "file", "preview.png")
            {
                Headers = new HeaderDictionary(),
                ContentType = "image/png"
            }
        };

        var admin = await AdminClientAsync();
        var (response, uploaded) = await admin.POSTAsync<FileUploadEndpoint, FileUploadRequest, FileUploadResponse>(request, sendAsFormData: true);
        DeleteAfterTest(uploaded);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        uploaded.Id.Should().NotBeEmpty();
        return uploaded.Id;
    }

    /// <summary>
    /// Stores a file the way an upload made before uploads were checked could have, written straight to
    /// storage and the database, and returns its identifier.
    /// </summary>
    /// <param name="bytes">The content.</param>
    /// <param name="originalFileName">The name it was uploaded under; its extension is the stored name's.</param>
    /// <param name="contentType">The content type recorded on the row.</param>
    private async Task<Guid> StoreLegacyFileAsync(byte[] bytes, string originalFileName, string contentType)
    {
        var id = Guid.NewGuid();
        var storedName = $"{id}{Path.GetExtension(originalFileName)}";
        await using (var stream = new MemoryStream(bytes))
        {
            await Service<IStorageProvider>().SaveAsync(stream, storedName, contentType);
        }

        DeleteAfterTest(new FileUploadResponse { Id = id, FileName = storedName });

        DbContext.StoredFiles.Add(new StoredFile { Id = id, FileName = storedName, OriginalFileName = originalFileName, ContentType = contentType });
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        return id;
    }
}
