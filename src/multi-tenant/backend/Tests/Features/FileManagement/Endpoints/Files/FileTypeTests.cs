using System.Text.Json.Nodes;
using Backend.Features.FileManagement.Core;
using Backend.Features.FileManagement.Endpoints.Files;
using Backend.Features.Settings.Core.Entities;
using Backend.Tests.Fakes;

namespace Backend.Tests.Features.FileManagement.Endpoints.Files;

/// <summary>
/// Tests for the file-type rules <see cref="FileUploadEndpoint"/> holds every upload to: the extension must
/// be in the <c>Files</c> setting the scope resolves and never on the deny list, the leading bytes must
/// match the extension for a type with a known signature, a refused upload stores nothing, and the stored
/// content type is the server's rather than the client's.
/// </summary>
/// <remarks>
/// Every setting row is written for a tenant the test creates, never for the platform or the Default
/// tenant: the file suite runs beside every other class, and a narrowed platform list would refuse their
/// uploads.
/// </remarks>
public class FileTypeTests(App app) : FileTestsBase(app)
{
    private const string Files = FileManagementSettingsProvider.FilesSettingName;

    /// <summary>A pdf's first bytes and a line of text.</summary>
    private static readonly byte[] _pdf = SignedContent(PdfSignature, "a pdf");

    /// <summary>
    /// Verifies that each default type is accepted with real leading bytes, and recorded with the content
    /// type the server assigns its extension.
    /// </summary>
    /// <param name="fileName">The name the file is uploaded under.</param>
    /// <param name="hexSignature">The file's leading bytes, as hex.</param>
    /// <param name="serverContentType">The type the server's extension table assigns.</param>
    [Theory]
    [InlineData("photo.png", "89504E470D0A1A0A", "image/png")]
    [InlineData("photo.jpg", "FFD8FFE0", "image/jpeg")]
    [InlineData("photo.jpeg", "FFD8FFE1", "image/jpeg")]
    [InlineData("anim.gif", "474946383961", "image/gif")]
    [InlineData("still.gif", "474946383761", "image/gif")]
    [InlineData("photo.webp", "524946460000000057454250", "image/webp")]
    [InlineData("report.pdf", "255044462D", "application/pdf")]
    [InlineData("archive.zip", "504B0304", "application/x-zip-compressed")]
    [InlineData("empty.zip", "504B0506", "application/x-zip-compressed")]
    [InlineData("letter.docx", "504B0304", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")]
    [InlineData("sheet.xlsx", "504B0304", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")]
    [InlineData("deck.pptx", "504B0304", "application/vnd.openxmlformats-officedocument.presentationml.presentation")]
    [InlineData("notes.txt", "", "text/plain")]
    [InlineData("table.csv", "", "text/csv")]
    public async Task Default_Type_With_Its_Signature_Is_Accepted(string fileName, string hexSignature, string serverContentType)
    {
        var client = await MemberClientAsync();
        var bytes = SignedContent(Convert.FromHexString(hexSignature), "content");

        var storedName = await UploadAsync(client, bytes, fileName, "application/octet-stream");

        (await StoredFileAsync(storedName)).ContentType.Should().Be(serverContentType, "the recorded type is the server's for the extension");
        storedName.Should().EndWith(Path.GetExtension(fileName));
    }

    /// <summary>
    /// Verifies that the content type a client claims is never recorded: a png claimed as html is recorded
    /// as a png.
    /// </summary>
    [Fact]
    public async Task Stored_Content_Type_Ignores_The_Clients()
    {
        var client = await MemberClientAsync();

        var storedName = await UploadAsync(client, SignedContent(PngSignature, "pixels"), "photo.png", "text/html");

        (await StoredFileAsync(storedName)).ContentType.Should().Be("image/png");
    }

    /// <summary>
    /// Verifies that an upper-case extension is compared as lowercase and stored lowercase.
    /// </summary>
    [Fact]
    public async Task Upper_Case_Extension_Is_Accepted_And_Stored_Lowercase()
    {
        var client = await MemberClientAsync();

        var storedName = await UploadAsync(client, SignedContent(PngSignature, "pixels"), "PHOTO.PNG", "image/png");

        storedName.Should().EndWith(".png");
        (await StoredFileAsync(storedName)).OriginalFileName.Should().Be("PHOTO.PNG");
    }

    /// <summary>
    /// Verifies that a type a browser would run is refused even when the tenant's stored setting lists it -
    /// written straight to the database, since the setting's validator refuses such a list on save.
    /// </summary>
    /// <param name="extension">The denied extension.</param>
    [Theory]
    [InlineData("html")]
    [InlineData("svg")]
    [InlineData("js")]
    public async Task Denied_Extension_Is_Refused_Even_When_The_Tenant_Lists_It(string extension)
    {
        var tenant = await CreateTenantAsync();
        await SetTenantAllowedExtensionsAsync(tenant.Id, "png", extension);
        var client = await MemberClientAsync(tenant.Id);

        await AssertRefusedAsync(client, "<script>alert(1)</script>"u8.ToArray(), $"{Guid.NewGuid():N}.{extension}");
    }

    /// <summary>
    /// Verifies that a png whose bytes are an html page is refused.
    /// </summary>
    [Fact]
    public async Task Png_Whose_Bytes_Are_Html_Is_Refused()
    {
        var client = await MemberClientAsync();

        await AssertRefusedAsync(client, "<html><script>alert(1)</script></html>"u8.ToArray(), $"{Guid.NewGuid():N}.png", "image/png");
    }

    /// <summary>
    /// Verifies that each type with a known signature is refused when its bytes do not carry it.
    /// </summary>
    /// <param name="extension">The extension the upload claims.</param>
    [Theory]
    [InlineData("jpg")]
    [InlineData("jpeg")]
    [InlineData("gif")]
    [InlineData("webp")]
    [InlineData("pdf")]
    [InlineData("zip")]
    [InlineData("docx")]
    [InlineData("xlsx")]
    [InlineData("pptx")]
    public async Task Signature_Mismatch_Is_Refused(string extension)
    {
        var client = await MemberClientAsync();

        // a png's bytes under another type's name: a real signature, just not this one
        await AssertRefusedAsync(client, SignedContent(PngSignature, "pixels"), $"{Guid.NewGuid():N}.{extension}");
    }

    /// <summary>
    /// Verifies that an empty file of a type with a signature is refused - it carries no signature at all.
    /// </summary>
    [Fact]
    public async Task Empty_File_Of_A_Signed_Type_Is_Refused()
    {
        var client = await MemberClientAsync();

        await AssertRefusedAsync(client, [], $"{Guid.NewGuid():N}.pdf");
    }

    /// <summary>
    /// Verifies that a file with no extension is refused.
    /// </summary>
    [Fact]
    public async Task File_Without_Extension_Is_Refused()
    {
        var client = await MemberClientAsync();

        await AssertRefusedAsync(client, "plain text"u8.ToArray(), $"README-{Guid.NewGuid():N}");
    }

    /// <summary>
    /// Verifies that an extension one tenant removes from its list is refused in that tenant and still
    /// accepted in another.
    /// </summary>
    [Fact]
    public async Task Extension_Removed_In_One_Tenant_Is_Refused_There_Only()
    {
        var narrowed = await CreateTenantAsync();
        var other = await CreateTenantAsync();
        await SetTenantAllowedExtensionsAsync(narrowed.Id, "png", "txt");
        var narrowedClient = await MemberClientAsync(narrowed.Id);
        var otherClient = await MemberClientAsync(other.Id);

        await AssertRefusedAsync(narrowedClient, _pdf, $"{Guid.NewGuid():N}.pdf");

        var storedName = await UploadAsync(otherClient, _pdf, "report.pdf", "application/pdf");
        (await StoredFileAsync(storedName)).TenantId.Should().Be(other.Id, "the other tenant keeps the default list");
    }

    /// <summary>
    /// Verifies that a tenant may widen its list with an extension the default leaves out.
    /// </summary>
    [Fact]
    public async Task Extension_Added_By_A_Tenant_Is_Accepted_There()
    {
        var tenant = await CreateTenantAsync();
        await SetTenantAllowedExtensionsAsync(tenant.Id, "md");
        var client = await MemberClientAsync(tenant.Id);

        var storedName = await UploadAsync(client, "# Notes"u8.ToArray(), "notes.md", "text/plain");

        (await StoredFileAsync(storedName)).ContentType.Should().Be("text/markdown");
        await AssertRefusedAsync(client, SignedContent(PngSignature, "pixels"), $"{Guid.NewGuid():N}.png");
    }

    /// <summary>
    /// Verifies that the platform's list reaches a tenant that sets none of its own - simulated for a
    /// tenant this test owns, so no other class sees the narrowed list.
    /// </summary>
    [Fact]
    public async Task Platform_List_Is_Inherited_By_A_Tenant_Without_Its_Own()
    {
        var tenant = await CreateTenantAsync();
        Service<PlatformSettingOverlays>().Apply(tenant.Id, Files, AllowedExtensions("pdf"));
        var client = await MemberClientAsync(tenant.Id);

        await AssertRefusedAsync(client, SignedContent(PngSignature, "pixels"), $"{Guid.NewGuid():N}.png");
        await UploadAsync(client, _pdf, "report.pdf", "application/pdf");
    }

    #region Helpers

    /// <summary>
    /// A client for a fresh member of <paramref name="tenantId"/>, or of a tenant made for the call.
    /// </summary>
    /// <param name="tenantId">The tenant to act in, or <see langword="null"/> for a new one.</param>
    /// <returns>The member's client, acting in the tenant.</returns>
    private async Task<HttpClient> MemberClientAsync(Guid? tenantId = null)
    {
        var id = tenantId ?? (await CreateTenantAsync()).Id;
        var member = await CreateTenantUserAsync(id);
        return await ClientForAsync(member.Username, id);
    }

    /// <summary>
    /// Writes the tenant's own <c>Files</c> row straight to the database, bypassing the setting's validator.
    /// </summary>
    /// <param name="tenantId">The tenant the row belongs to.</param>
    /// <param name="extensions">The list to store.</param>
    private async Task SetTenantAllowedExtensionsAsync(Guid tenantId, params string[] extensions)
    {
        using var tenantScope = TenantContext.BeginTenant(tenantId);
        DbContext.SettingValues.Add(new SettingValue { Name = Files, Values = AllowedExtensions(extensions).ToJsonString() });
        await DbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static JsonObject AllowedExtensions(params string[] extensions)
        => new() { ["allowedExtensions"] = new JsonArray([.. extensions.Select(extension => (JsonNode)JsonValue.Create(extension))]) };

    /// <summary>
    /// Uploads the bytes and asserts the refusal: 400 <c>fileTypeNotAllowed</c> named <c>file</c>, no
    /// record naming the upload, and no stored content holding its bytes.
    /// </summary>
    /// <param name="client">The client to upload as.</param>
    /// <param name="bytes">The content.</param>
    /// <param name="fileName">A name no other upload uses.</param>
    /// <param name="contentType">The content type the client claims.</param>
    private async Task AssertRefusedAsync(HttpClient client, byte[] bytes, string fileName, string contentType = "application/octet-stream")
    {
        var contentBefore = StoredContentNames();

        var (response, refusal) = await client.POSTAsync<FileUploadEndpoint, FileUploadRequest, ProblemDetails>(
            UploadRequest(bytes, fileName, contentType),
            sendAsFormData: true);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "the upload is refused rather than answered with a stored name");
        refusal.Errors.Should().ContainSingle();
        refusal.Errors.First().Code.Should().Be(ErrorCodes.FileTypeNotAllowed.Value);
        refusal.Errors.First().Name.Should().Be("file");
        (await AnyStoredFileNamedAsync(fileName)).Should().BeFalse("a refused upload records nothing");

        // Classes outside the file suite's collection may upload meanwhile, so what is weighed is whether
        // any file that appeared holds these bytes, rather than whether any file appeared at all.
        var appeared = StoredContentNames().Except(contentBefore).ToList();
        foreach (var name in appeared)
        {
            await using var stored = await StorageProvider.GetAsync(name);
            if (stored is null)
            {
                continue;
            }

            using var held = new MemoryStream();
            await stored.CopyToAsync(held, TestContext.Current.CancellationToken);
            held.ToArray().Should().NotEqual(bytes, "a refused upload stores no bytes");
        }
    }

    #endregion
}
