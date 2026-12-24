using Backend.Features.Audit.Core;
using Backend.Features.FileManagement.Core.Entities;
using static Backend.Tests.Features.Audit.AuditEntries;

namespace Backend.Tests.Features.FileManagement;

/// <summary>
/// Tests that an uploaded file is recorded in the audit log.
/// </summary>
public class StoredFileAuditTests(App app) : FileTestsBase(app)
{
    [Fact]
    public async Task Uploading_And_Deleting_A_File_Is_Recorded()
    {
        var uploader = await CreateUploaderAsync(Allow.File_Delete);
        var client = await ClientForAsync(uploader.Username);

        var name = await UploadAsync(client, "content", "minutes.txt", accountOwned: true);
        var id = (await StoredFileAsync(name)).Id;
        (await RequestDeleteAsync(client, name)).IsSuccessStatusCode.Should().BeTrue();

        var entries = await EntriesOfAsync<StoredFile>(DbContext, id);
        entries.Select(entry => entry.Action).Should().Equal(AuditAction.Created, AuditAction.Deleted);
        entries.Should().OnlyContain(entry => entry.EntityName == "minutes.txt" && entry.ActorId == uploader.Id);
        FieldsOf(entries[0])["fileName"].New!.GetValue<string>().Should().Be(name);
        FieldsOf(entries[1])["fileName"].Old!.GetValue<string>().Should().Be(name);
    }
}
