using System.Text;
using Backend.Features.FileManagement.Endpoints.Files;
using Backend.ShareData;

namespace Backend.Tests.Features.FileManagement.Endpoints.Files;

/// <summary>
/// Tests for <see cref="FileUploadEndpoint"/>: that an unauthenticated caller is refused before
/// anything is stored, that an application file takes <see cref="Allow.File_Upload"/> - which the seeded
/// administrator holds and a signed-up visitor does not - and that an account-owned upload takes no
/// permission at all.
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
    /// Verifies that an application-file upload by an account without <see cref="Allow.File_Upload"/> is
    /// refused with 403 <c>permissionDenied</c> and stores neither a record nor any bytes.
    /// </summary>
    /// <remarks>
    /// The account holds another file permission, so the refusal is the missing upload permission rather
    /// than the absence of any grant at all.
    /// </remarks>
    [Fact]
    public async Task Application_Upload_Without_File_Upload_Is_Refused()
    {
        var member = await CreateUserAsync(await CreateRoleAsync(Allow.File_Delete));
        var client = await ClientForAsync(member.Username);

        await AssertRefusedAsync(client);
    }

    /// <summary>
    /// Verifies that an account holding the role a sign-up is given - an ordinary visitor - cannot
    /// upload an application file, but can upload one of its own.
    /// </summary>
    [Fact]
    public async Task Signed_Up_Visitor_Uploads_Only_Account_Owned_Files()
    {
        var userRoleId = await DbContext.Roles
            .AsNoTracking()
            .Where(role => role.NameNormalized == DataSeeder.UserRoleName.ToLowerInvariant())
            .Select(role => role.Id)
            .SingleAsync(TestContext.Current.CancellationToken);
        var visitor = await CreateUserAsync(userRoleId);
        var client = await ClientForAsync(visitor.Username);

        await AssertRefusedAsync(client);

        var storedName = await UploadAsync(client, SignedContent(PngSignature, "my avatar"), "avatar.png", "image/png", accountOwned: true);
        (await StoredFileAsync(storedName)).OwnerUserId.Should().Be(visitor.Id);
    }

    /// <summary>
    /// Verifies that an account holding <see cref="Allow.File_Upload"/> stores an application file.
    /// </summary>
    [Fact]
    public async Task Application_Upload_With_File_Upload_Is_Stored()
    {
        var member = await CreateUploaderAsync();
        var client = await ClientForAsync(member.Username);

        var storedName = await UploadAsync(client, "notes the application keeps");

        var stored = await StoredFileAsync(storedName);
        stored.OwnerUserId.Should().BeNull("an application file belongs to no account");
        stored.OriginalFileName.Should().Be(NotesFileName);
    }

    /// <summary>
    /// Verifies that the seeded administrator holds <see cref="Allow.File_Upload"/>.
    /// </summary>
    [Fact]
    public async Task Seeded_Administrator_May_Upload_Application_Files()
    {
        await SetAuthTokenAsync();

        var storedName = await UploadAsync(Client, "the administrator's notes");

        (await StoredFileAsync(storedName)).OwnerUserId.Should().BeNull();
    }

    /// <summary>
    /// Verifies that an account-owned upload by an account holding no role at all is stored, attributed
    /// to that account.
    /// </summary>
    [Fact]
    public async Task Account_Owned_Upload_Needs_No_Permission()
    {
        var member = await CreateUserAsync();
        var client = await ClientForAsync(member.Username);

        var storedName = await UploadAsync(client, SignedContent(PngSignature, "my avatar"), "avatar.png", "image/png", accountOwned: true);

        (await StoredFileAsync(storedName)).OwnerUserId.Should().Be(member.Id, "every account may set its own picture");
    }

    /// <summary>
    /// Verifies that an unauthenticated upload is refused with the standard unauthenticated response.
    /// </summary>
    [Fact]
    public async Task Unauthenticated()
    {
        ClearAuthToken();

        var (response, uploaded) = await Client
            .POSTAsync<FileUploadEndpoint, FileUploadRequest, FileUploadResponse>(UploadRequest("anonymous upload"), sendAsFormData: true);
        DeleteAfterTest(uploaded);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized,
            "an anonymous caller has no account, so there would be nothing to attribute the file to");
    }

    /// <summary>
    /// Uploads an application file and asserts the refusal: 403 <c>permissionDenied</c>, no record naming
    /// the upload, and nothing new in storage.
    /// </summary>
    /// <param name="client">The client to upload as.</param>
    private async Task AssertRefusedAsync(HttpClient client)
    {
        var submittedName = $"{Guid.NewGuid():N}.txt";
        var content = Encoding.UTF8.GetBytes($"an application file this account may not store {Guid.NewGuid():N}");
        var contentBefore = StoredContentNames();

        var (response, refusal) = await client
            .POSTAsync<FileUploadEndpoint, FileUploadRequest, ProblemDetails>(
                UploadRequest(content, submittedName, NotesContentType),
                sendAsFormData: true);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "storing an application file takes File.Upload");
        refusal.Errors.Should().ContainSingle()
               .Which.Code.Should().Be(ErrorCodes.PermissionDenied.Value);

        (await AnyStoredFileNamedAsync(submittedName)).Should().BeFalse("a refused upload records nothing");
        await AssertNoStoredContentHoldsAsync(contentBefore, content);
    }
}
