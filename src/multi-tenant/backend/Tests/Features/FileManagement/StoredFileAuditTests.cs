using Backend.Features.Audit.Core;
using Backend.Features.FileManagement.Core.Entities;
using Backend.Features.Identity.Core.Entities;
using static Backend.Tests.Features.Audit.AuditEntries;

namespace Backend.Tests.Features.FileManagement;

/// <summary>
/// Tests that an uploaded file is recorded in the audit log, and in which log.
/// </summary>
public class StoredFileAuditTests(App app) : FileTestsBase(app)
{
    [Fact]
    public async Task Uploading_And_Deleting_A_File_Is_Recorded()
    {
        var tenant = await CreateTenantAsync();
        var uploader = await CreateUploaderAsync(tenant.Id, Allow.File_Delete);
        var client = await ClientForAsync(uploader.Username, tenant.Id);

        var name = await UploadAsync(client, "content", "minutes.txt");
        var id = (await StoredFileAsync(name)).Id;
        (await RequestDeleteAsync(client, name)).IsSuccessStatusCode.Should().BeTrue();

        var entries = await EntriesOfAsync<StoredFile>(DbContext, id);
        entries.Select(entry => entry.Action).Should().Equal(AuditAction.Created, AuditAction.Deleted);
        entries.Should().OnlyContain(entry => entry.EntityName == "minutes.txt" && entry.ActorId == uploader.Id && entry.TenantId == tenant.Id);
        FieldsOf(entries[0])["fileName"].New!.GetValue<string>().Should().Be(name);
        FieldsOf(entries[1])["fileName"].Old!.GetValue<string>().Should().Be(name);
    }

    [Fact]
    public async Task A_Members_Own_File_Is_In_The_Log_Of_The_Tenant_It_Acts_In()
    {
        var tenant = await CreateTenantAsync();
        var member = await CreateTenantUserAsync(tenant.Id, await CreateTenantRoleAsync(tenant.Id, Allow.File_Delete));

        var entries = await UploadAndDeleteOwnFileAsync(await ClientForAsync(member.Username, tenant.Id), member);

        entries.Should().OnlyContain(entry => entry.TenantId == tenant.Id);
    }

    [Fact]
    public async Task A_Platform_Accounts_Own_File_Is_In_The_Platforms_Log()
    {
        var tenant = await CreateTenantAsync();
        var account = await SignInAsPlatformAdministratorEnteringAsync(tenant.Id, await CreateTenantRoleAsync(tenant.Id, Allow.File_Delete));

        var entries = await UploadAndDeleteOwnFileAsync(Client, account);

        entries.Should().OnlyContain(entry => entry.TenantId == null);
    }

    private async Task<List<Backend.Features.Audit.Core.Entities.AuditLog>> UploadAndDeleteOwnFileAsync(HttpClient client, User owner)
    {
        var name = await UploadAsync(client, "content", "portrait.txt", accountOwned: true);
        var file = await StoredFileAsync(name);
        file.OwnerUserId.Should().Be(owner.Id);
        file.TenantId.Should().BeNull();
        (await RequestDeleteAsync(client, name)).IsSuccessStatusCode.Should().BeTrue();

        var entries = await EntriesOfAsync<StoredFile>(DbContext, file.Id);
        entries.Select(entry => entry.Action).Should().Equal(AuditAction.Created, AuditAction.Deleted);
        return entries;
    }
}
