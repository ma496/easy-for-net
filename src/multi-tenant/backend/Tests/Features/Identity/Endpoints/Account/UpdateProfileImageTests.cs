using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Endpoints.Account;
using Backend.Tests.Features.FileManagement;

namespace Backend.Tests.Features.Identity.Endpoints.Account;

/// <summary>
/// Tests that <see cref="UpdateProfileEndpoint"/> accepts as the profile image only a file the caller
/// uploaded as its own, and deletes the image it replaces only when that file is the caller's own too.
/// </summary>
/// <remarks>
/// A stored file name is an address, not a permission. Were any name accepted, a member could set a
/// tenant's file - or another account's - as its picture and have it deleted by its next change, a
/// delete no <c>File.Delete</c> check would ever see. Every account, tenant and file here is the test's
/// own, and each assertion names the specific file it is about, since the uploads folder is shared.
/// </remarks>
public class UpdateProfileImageTests(App app) : FileTestsBase(app)
{
    [Fact]
    public async Task Tenant_Owned_File_Is_Refused_And_Kept()
    {
        var (client, account, tenantId) = await MemberAsync();
        var tenantFile = await UploadAsync(client, PngSignature, $"{Guid.NewGuid()}.png", "image/png");

        await AssertRefusedAsync(client, account, tenantFile);

        (await StoredFileAsync(tenantFile)).TenantId.Should().Be(tenantId);
        StorageProvider.Exists(tenantFile).Should().BeTrue("a refused image deletes nothing");
    }

    [Fact]
    public async Task Another_Accounts_File_Is_Refused_And_Kept()
    {
        var (client, account, _) = await MemberAsync();
        var (otherClient, _, _) = await MemberAsync();
        var othersFile = await UploadAsync(otherClient, PngSignature, $"{Guid.NewGuid()}.png", "image/png", accountOwned: true);

        await AssertRefusedAsync(client, account, othersFile);

        (await StoredFileExistsAsync(othersFile)).Should().BeTrue();
        StorageProvider.Exists(othersFile).Should().BeTrue("another account's file is not the caller's to delete");
    }

    [Fact]
    public async Task Unknown_File_Is_Refused()
    {
        var (client, account, _) = await MemberAsync();

        await AssertRefusedAsync(client, account, $"{Guid.NewGuid()}.png");
    }

    [Fact]
    public async Task Own_File_Is_Set_Replaced_And_Cleared()
    {
        var (client, account, _) = await MemberAsync();
        var first = await UploadAsync(client, PngSignature, $"{Guid.NewGuid()}.png", "image/png", accountOwned: true);
        var second = await UploadAsync(client, PngSignature, $"{Guid.NewGuid()}.png", "image/png", accountOwned: true);

        var (setResponse, set) = await UpdateAsync(client, account, first);
        setResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        set.Image.Should().Be(first);

        // re-sending the image already set is not a change
        var (againResponse, _) = await UpdateAsync(client, account, first);
        againResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        (await StoredFileExistsAsync(first)).Should().BeTrue();

        var (replaceResponse, replaced) = await UpdateAsync(client, account, second);
        replaceResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        replaced.Image.Should().Be(second);
        (await StoredFileExistsAsync(first)).Should().BeFalse("the replaced own image is deleted");
        StorageProvider.Exists(first).Should().BeFalse();

        var (clearResponse, cleared) = await UpdateAsync(client, account, null);
        clearResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        cleared.Image.Should().BeNull();
        (await ImageOfAsync(account.Id)).Should().BeNull();
        (await StoredFileExistsAsync(second)).Should().BeFalse("the cleared own image is deleted");
        StorageProvider.Exists(second).Should().BeFalse();
    }

    [Fact]
    public async Task Legacy_Image_That_Is_Not_Own_Is_Kept_When_Resent_Or_Replaced()
    {
        var (client, account, tenantId) = await MemberAsync();
        var legacy = await UploadAsync(client, PngSignature, $"{Guid.NewGuid()}.png", "image/png");
        await DbContext.Users
            .Where(u => u.Id == account.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.Image, legacy), TestContext.Current.CancellationToken);

        var (resendResponse, _) = await UpdateAsync(client, account, legacy);
        resendResponse.StatusCode.Should().Be(HttpStatusCode.OK, "the stored image is not re-judged when it does not change");

        var own = await UploadAsync(client, PngSignature, $"{Guid.NewGuid()}.png", "image/png", accountOwned: true);
        var (replaceResponse, replaced) = await UpdateAsync(client, account, own);

        replaceResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        replaced.Image.Should().Be(own);
        (await StoredFileAsync(legacy)).TenantId.Should().Be(tenantId);
        StorageProvider.Exists(legacy).Should().BeTrue("a replaced image that is not the caller's own is left in place");
    }

    /// <summary>A member of a tenant of its own, holding <see cref="Allow.File_Upload"/>, and its client.</summary>
    private async Task<(HttpClient Client, User Account, Guid TenantId)> MemberAsync()
    {
        var tenant = await CreateTenantAsync();
        var account = await CreateUploaderAsync(tenant.Id);
        return (await ClientForAsync(account.Username, tenant.Id), account, tenant.Id);
    }

    private static Task<TestResult<UserUpdateProfileResponse>> UpdateAsync(HttpClient client, User account, string? image)
        => client.POSTAsync<UpdateProfileEndpoint, UserUpdateProfileRequest, UserUpdateProfileResponse>(new()
        {
            Email = account.Email,
            FirstName = "Profile",
            Image = image
        });

    /// <summary>Asserts the image is refused with <c>profileImageInvalid</c> and the profile is unchanged.</summary>
    private async Task AssertRefusedAsync(HttpClient client, User account, string image)
    {
        var (response, refusal) = await client
            .POSTAsync<UpdateProfileEndpoint, UserUpdateProfileRequest, ProblemDetails>(new()
            {
                Email = account.Email,
                FirstName = "Changed",
                Image = image
            });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        refusal.Errors.Should().ContainSingle(e => e.Name == "image" && e.Code == ErrorCodes.ProfileImageInvalid.Value);

        var stored = await DbContext.Users.AsNoTracking()
            .Where(u => u.Id == account.Id)
            .Select(u => new { u.Image, u.FirstName })
            .SingleAsync(TestContext.Current.CancellationToken);
        stored.Image.Should().BeNull("a refused image changes nothing");
        stored.FirstName.Should().NotBe("Changed", "a refused update changes nothing");
    }

    private async Task<string?> ImageOfAsync(Guid userId)
        => await DbContext.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => u.Image)
            .SingleAsync(TestContext.Current.CancellationToken);
}
