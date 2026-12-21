using System.Text;
using Backend.Features.FileManagement.Endpoints.Files;

namespace Backend.Tests.Features.FileManagement.Endpoints.Files;

/// <summary>
/// Tests for <see cref="FileUploadEndpoint"/>: that a tenant-scoped upload is attributed to the tenant
/// the caller is acting in, that one reached with no tenant active is refused and stores
/// nothing, that it takes <see cref="Allow.File_Upload"/> while an account-owned one takes no permission,
/// and that an unauthenticated caller is refused before any of that.
/// </summary>
/// <remarks>
/// Attribution is read off the record and off the file's reach rather than off the response, because the
/// response names only the stored file: what a caller supplied is an original filename and how the file
/// is attributed, and the first of those is not what decides the second. The upload that is refused is
/// weighed against both places it could have left something - a record, or bytes in storage - since a
/// refusal that stored either would be a refusal in name only.
/// </remarks>
public class FileUploadTests(App app) : FileTestsBase(app)
{
    /// <summary>
    /// Verifies that a tenant-scoped file is attributed to the tenant the uploading caller is acting in
    /// and read back from there.
    /// </summary>
    /// <remarks>
    /// The file is read back in its own tenant as well as attributed, so "belongs to this tenant" is
    /// shown to mean the tenant can be served it rather than that a column was filled in.
    /// </remarks>
    [Fact]
    public async Task Upload_Is_Attributed_To_The_Active_Tenant()
    {
        var tenant = await CreateTenantAsync();
        var member = await CreateUploaderAsync(tenant.Id);
        var client = await ClientForAsync(member.Username, tenant.Id);

        const string content = "the notes this tenant uploaded";

        var (response, uploaded) = await client
            .POSTAsync<FileUploadEndpoint, FileUploadRequest, FileUploadResponse>(UploadRequest(content), sendAsFormData: true);
        DeleteAfterTest(uploaded);

        response.StatusCode.Should().Be(HttpStatusCode.OK, "a member acting in a tenant may store a file for it");
        uploaded.FileName.Should().NotBeNullOrWhiteSpace("the upload answers with the name the file was stored under");

        var stored = await StoredFileAsync(uploaded.FileName);

        stored.TenantId.Should().Be(tenant.Id,
            "a tenant-scoped file is attributed to the tenant active at the time of upload, and the caller supplied no tenant for it");
        stored.OwnerUserId.Should().BeNull(
            "it belongs to the tenant rather than to the account that happened to upload it, which is what makes it the tenant's data");
        stored.OriginalFileName.Should().Be(NotesFileName, "the name submitted is kept as the file's own name, the stored name being generated");

        var read = await RequestContentAsync(client, uploaded.FileName);

        read.StatusCode.Should().Be(HttpStatusCode.OK, "the tenant it was attributed to is the tenant it is served in");
        (await read.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Be(content);
    }

    /// <summary>
    /// Verifies that an upload of a tenant-scoped file reached with no active tenant is refused and
    /// stores neither a record nor any bytes.
    /// </summary>
    /// <remarks>
    /// The uploader belongs to the platform tier, which is the standing that signs in acting in no
    /// tenant at all: there is then no tenant for a tenant-scoped file to belong to, and this endpoint
    /// says so rather than storing one that belongs nowhere. The refusal is weighed against the storage
    /// directory as well as against the records, because a stored file whose record was never written
    /// would be unreachable content that nothing would ever tidy away.
    /// </remarks>
    [Fact]
    public async Task Upload_Without_An_Active_Tenant_Is_Refused()
    {
        var first = await CreateTenantAsync();
        var second = await CreateTenantAsync();
        var unattached = await CreateDualTenantMemberAsync(first.Id, second.Id);
        await MarkAsPlatformAccountAsync(unattached.Id);
        var client = await ClientForAsync(unattached.Username);

        // A name no other run can submit, so "no record names it" is a statement about this upload
        // rather than about whether anything else happened to be called this.
        var submittedName = $"{Guid.NewGuid():N}.txt";

        var content = Encoding.UTF8.GetBytes($"a file with no tenant to belong to {Guid.NewGuid():N}");
        var contentBefore = StoredContentNames();

        var (response, refusal) = await client
            .POSTAsync<FileUploadEndpoint, FileUploadRequest, ProblemDetails>(
                UploadRequest(content, submittedName, NotesContentType),
                sendAsFormData: true);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "the request is refused rather than answered with a stored name");
        refusal.Errors.Should().ContainSingle();
        refusal.Errors.First().Code.Should().Be(ErrorCodes.NoActiveTenant.Value,
            "the refusal names the missing tenant, so a caller can tell it from a file that was rejected for its own sake");

        (await AnyStoredFileNamedAsync(submittedName)).Should().BeFalse(
            "a refused upload records nothing, since a record naming no tenant would attribute the file to nobody");

        // The refusal is settled before the content is read, so no new file in storage holds its bytes.
        await AssertNoStoredContentHoldsAsync(contentBefore, content);
    }

    /// <summary>
    /// Verifies that a tenant-scoped upload by a member who does not hold <see cref="Allow.File_Upload"/>
    /// is refused with 403 <c>permissionDenied</c> and stores neither a record nor any bytes.
    /// </summary>
    /// <remarks>
    /// The member holds another file permission, so the refusal is the missing upload permission rather
    /// than the absence of any grant at all.
    /// </remarks>
    [Fact]
    public async Task Tenant_Upload_Without_File_Upload_Is_Refused()
    {
        var tenant = await CreateTenantAsync();
        var member = await CreateTenantUserAsync(tenant.Id, await CreateTenantRoleAsync(tenant.Id, Allow.File_Delete));
        var client = await ClientForAsync(member.Username, tenant.Id);

        var submittedName = $"{Guid.NewGuid():N}.txt";
        var content = Encoding.UTF8.GetBytes($"tenant data this member may not store {Guid.NewGuid():N}");
        var contentBefore = StoredContentNames();

        var (response, refusal) = await client
            .POSTAsync<FileUploadEndpoint, FileUploadRequest, ProblemDetails>(
                UploadRequest(content, submittedName, NotesContentType),
                sendAsFormData: true);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "storing a file as the tenant's data takes File.Upload");
        refusal.Errors.Should().ContainSingle()
               .Which.Code.Should().Be(ErrorCodes.PermissionDenied.Value);

        (await AnyStoredFileNamedAsync(submittedName)).Should().BeFalse("a refused upload records nothing");
        await AssertNoStoredContentHoldsAsync(contentBefore, content);
    }

    /// <summary>
    /// Verifies that the Default tenant's seeded administrator holds <see cref="Allow.File_Upload"/> and
    /// may store a tenant-scoped file.
    /// </summary>
    [Fact]
    public async Task Seeded_Tenant_Administrator_May_Upload_Tenant_Files()
    {
        await SetAuthTokenAsync();

        var (response, uploaded) = await Client
            .POSTAsync<FileUploadEndpoint, FileUploadRequest, FileUploadResponse>(UploadRequest("the administrator's notes"), sendAsFormData: true);
        DeleteAfterTest(uploaded);

        response.StatusCode.Should().Be(HttpStatusCode.OK, "the seeded administrator role holds every tenant-scoped permission, File.Upload among them");
        (await StoredFileAsync(uploaded.FileName)).TenantId.Should().Be(TestTenants.BootstrapTenantId);
    }

    /// <summary>
    /// Verifies that an account-owned upload - a profile image - by a member holding no permission at
    /// all is stored, attributed to that account.
    /// </summary>
    [Fact]
    public async Task Account_Owned_Upload_Needs_No_Permission()
    {
        var tenant = await CreateTenantAsync();
        var member = await CreateTenantUserAsync(tenant.Id);
        var client = await ClientForAsync(member.Username, tenant.Id);

        var storedName = await UploadAsync(client, SignedContent(PngSignature, "my avatar"), "avatar.png", "image/png", accountOwned: true);

        var stored = await StoredFileAsync(storedName);
        stored.OwnerUserId.Should().Be(member.Id, "every account may set its own picture, whatever it may do in the tenant");
        stored.TenantId.Should().BeNull();
    }

    /// <summary>
    /// Verifies that an unauthenticated upload is refused with the standard unauthenticated response
    ///.
    /// </summary>
    [Fact]
    public async Task Unauthenticated()
    {
        ClearAuthToken();

        var (response, uploaded) = await Client
            .POSTAsync<FileUploadEndpoint, FileUploadRequest, FileUploadResponse>(UploadRequest("anonymous upload"), sendAsFormData: true);
        DeleteAfterTest(uploaded);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "an anonymous caller has no tenant and no account, so there would be nothing to attribute the file to");
    }
}
