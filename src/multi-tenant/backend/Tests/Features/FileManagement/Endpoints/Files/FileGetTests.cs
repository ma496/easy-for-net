using System.Text;
using Backend.Features.FileManagement.Endpoints.Files;
using Backend.Features.Tenancy.Endpoints.Tenants;

namespace Backend.Tests.Features.FileManagement.Endpoints.Files;

/// <summary>
/// Tests for <see cref="FileGetEndpoint"/>: that a file attributed to another tenant is refused with the
/// code that names why, that knowing the stored name buys nothing, that a file
/// uploaded in a tenant stops being served once that tenant is deleted while being retained, and
/// that an unauthenticated caller is refused before any of that; and how a granted file is served -
/// typed and disposed of by its stored name's extension, with nosniff and a sandbox.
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
    /// Verifies that a caller acting in one tenant is refused a file attributed to another, with the code
    /// that names the refusal, the file left intact, and its own tenant still served.
    /// </summary>
    [Fact]
    public async Task Cross_Tenant_File_Is_Refused()
    {
        var owner = await CreateTenantAsync();
        var other = await CreateTenantAsync();
        var ownerMember = await CreateTenantUserAsync(owner.Id);
        var stranger = await CreateTenantUserAsync(other.Id);

        const string content = "notes belonging to the first tenant";

        var ownerClient = await ClientForAsync(ownerMember.Username, owner.Id);
        var storedName = await UploadAsync(ownerClient, content);

        var strangerClient = await ClientForAsync(stranger.Username, other.Id);

        var (response, refusal) = await strangerClient
            .GETAsync<FileGetEndpoint, FileGetRequest, ProblemDetails>(new() { FileName = storedName });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "the file exists and belongs elsewhere, so the read is refused rather than answered");
        refusal.Errors.Should().ContainSingle();
        refusal.Errors.First().Code.Should().Be(ErrorCodes.CrossTenantFileAccess.Value,
            "the code names the attribution as the reason, so the refusal discloses nothing about the file beyond its not being this caller's");

        var raw = await RequestContentAsync(strangerClient, storedName);

        raw.StatusCode.Should().Be(response.StatusCode, "the same request answers the same way however it is read");
        (await raw.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().NotContain(content,
            "the refusal is an error description, so not one byte of the file reaches a caller it does not belong to");

        // Refused, not consumed: the owner goes on being served the very file the other tenant was
        // refused, which is what makes this a refusal of access rather than of the file's existence.
        var ownerRead = await RequestContentAsync(ownerClient, storedName);

        ownerRead.StatusCode.Should().Be(HttpStatusCode.OK, "the tenant the file belongs to is still served it");
        (await ownerRead.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Be(content);
    }

    /// <summary>
    /// Verifies that the stored name itself, read from the record that attributes the file, yields no part
    /// of another tenant's content.
    /// </summary>
    /// <remarks>
    /// The name is taken from the record rather than from the upload response, because that is the value a
    /// stranger would have to come by for the guess to be a real one. A name that matches no record at all
    /// is asked for alongside it: that one is answered as missing, so the refusal of the real name is shown
    /// to be about the file's attribution rather than about this caller being refused every address.
    /// </remarks>
    [Fact]
    public async Task Guessed_Stored_Name_Does_Not_Yield_Another_Tenants_Content()
    {
        var owner = await CreateTenantAsync();
        var other = await CreateTenantAsync();
        var ownerMember = await CreateTenantUserAsync(owner.Id);
        var stranger = await CreateTenantUserAsync(other.Id);

        const string content = "notes a guessed name must not yield";

        var ownerClient = await ClientForAsync(ownerMember.Username, owner.Id);
        var uploadedName = await UploadAsync(ownerClient, content);

        var storedName = (await StoredFileAsync(uploadedName)).FileName;

        var strangerClient = await ClientForAsync(stranger.Username, other.Id);

        var (response, refusal) = await strangerClient
            .GETAsync<FileGetEndpoint, FileGetRequest, ProblemDetails>(new() { FileName = storedName });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        refusal.Errors.First().Code.Should().Be(ErrorCodes.CrossTenantFileAccess.Value,
            "knowing the stored name changes nothing, because the name is an address and the record is the permission");

        var raw = await RequestContentAsync(strangerClient, storedName);

        (await raw.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().NotContain(content,
            "zero content bytes reach the caller: the address was right and it bought nothing");

        var unknown = await RequestContentAsync(strangerClient, $"{Guid.NewGuid():N}.txt");

        unknown.StatusCode.Should().Be(HttpStatusCode.NotFound,
            "a name no record matches is answered as missing, so the refusal above is about the file rather than about the caller");
    }

    /// <summary>
    /// Verifies that a file uploaded in a tenant stops being served once that tenant is deleted, while
    /// the record attributing it and the stored bytes are retained - so deletion withdraws access without
    /// destroying data.
    /// </summary>
    /// <remarks>
    /// The file is served to the same client before the deletion, so the refusal that follows is provably
    /// the deletion's doing rather than a read that was never admissible. Deleting the tenant ends every
    /// session acting in it, so the member's token answers 401 before any file is looked up.
    /// </remarks>
    [Fact]
    public async Task Deleted_Tenant_Files_Are_Not_Served_But_Are_Retained()
    {
        var tenant = await CreateTenantAsync();
        var member = await CreateTenantUserAsync(tenant.Id);
        var memberClient = await ClientForAsync(member.Username, tenant.Id);

        const string content = "the deleted tenant's own file";
        var storedName = await UploadAsync(memberClient, content);

        var served = await RequestContentAsync(memberClient, storedName);

        served.StatusCode.Should().Be(HttpStatusCode.OK, "the tenant is in service and the file belongs to it");
        (await served.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Be(content);

        await SetPlatformAdminAuthTokenAsync();

        var (deleteResponse, _) = await Client
            .DELETEAsync<TenantDeleteEndpoint, TenantDeleteRequest, TenantDeleteResponse>(new() { Id = tenant.Id });

        deleteResponse.StatusCode.Should().Be(HttpStatusCode.OK, "a test that cannot delete the tenant cannot arrange what it asserts on");

        var (ended, _) = await memberClient
            .GETAsync<FileGetEndpoint, FileGetRequest, ProblemDetails>(new() { FileName = storedName });

        ended.StatusCode.Should().Be(
            HttpStatusCode.Unauthorized,
            "the deletion ended the member's session, so the read is refused before any file is considered");

        // A session the deletion did not end - the platform administrator's, in platform scope - reaches
        // the file lookup itself, which reports that the owning tenant is gone.
        var (refused, refusal) = await Client
            .GETAsync<FileGetEndpoint, FileGetRequest, ProblemDetails>(new() { FileName = storedName });

        refused.StatusCode.Should().Be(
            HttpStatusCode.BadRequest,
            "the file is looked up and found to have no live tenant to be served in, so the read is refused rather than answered");
        refusal.Errors.Should().ContainSingle();
        refusal.Errors.First().Code.Should().Be(
            ErrorCodes.TenantNotFound.Value,
            "the refusal names the state the file's tenant is in, which is a verdict about the file rather than about the caller's session");

        var raw = await RequestContentAsync(Client, storedName);

        raw.StatusCode.Should().Be(refused.StatusCode, "the same request answers the same way however it is read");
        (await raw.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().NotContain(
            content,
            "not one byte of the file reaches a caller whose tenant is gone");

        // Retained, not destroyed: the record still attributes the file to the tenant, and the bytes are
        // still in storage, so a deletion that was undone would find the tenant's files where it left them.
        var stored = await StoredFileAsync(storedName);

        stored.TenantId.Should().Be(tenant.Id, "the file stays attributed to the tenant it was uploaded in");
        stored.OriginalFileName.Should().Be(NotesFileName);
        StorageProvider.Exists(storedName).Should().BeTrue("the content is retained while the tenant is out of service");
    }

    /// <summary>
    /// Verifies that an unauthenticated read is refused with the standard unauthenticated response
    ///.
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
        var signature = originalFileName.EndsWith(".pdf", StringComparison.Ordinal) ? PdfSignature : ZipSignature;
        // the client's type is ignored on the way out, so a wrong one changes nothing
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
        var storedName = await StoreLegacyFileAsync(TestTenants.BootstrapTenantId, Encoding.UTF8.GetBytes(page), "x.html", "text/html");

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
