using System.Text.Json.Nodes;
using Backend.External.Email;
using Backend.Features.Audit.Core;
using Backend.Features.Audit.Core.Entities;
using Backend.Features.Settings.Core;
using Backend.Features.Settings.Core.Entities;
using Backend.Features.Settings.Endpoints.Settings;
using static Backend.Tests.Features.Audit.AuditEntries;

namespace Backend.Tests.Features.Settings;

/// <summary>
/// Tests that a stored setting is recorded property by property, and that no secret reaches the audit
/// log, in plain text or encrypted.
/// </summary>
public class SettingsAuditTests(App app) : SettingsTestsBase(app)
{
    private const string Email = EmailSettingsProvider.EmailSettingName;

    [Fact]
    public async Task Changing_The_Email_Server_Password_Never_Records_It()
    {
        var tenant = await CreateTenantAsync();
        var client = await TenantClientAsync(tenant.Id);
        var first = $"First{Guid.NewGuid():N}";
        var second = $"Second{Guid.NewGuid():N}";

        await SaveAsync(client, Email, new JsonObject { ["smtpPassword"] = first, ["senderName"] = "One" });
        var firstCipher = await StoredPasswordAsync(tenant.Id);
        await SaveAsync(client, Email, new JsonObject { ["smtpPassword"] = second, ["senderName"] = "One" });
        var secondCipher = await StoredPasswordAsync(tenant.Id);

        var entries = await EntriesAsync(Email, tenant.Id);
        entries.Select(entry => entry.Action).Should().Equal(AuditAction.Created, AuditAction.Updated);

        var created = FieldsOf(entries[0]);
        created.Keys.Should().BeEquivalentTo("smtpPassword", "senderName");
        created["senderName"].New!.GetValue<string>().Should().Be("One");
        AssertWithheld(created["smtpPassword"]);

        var updated = FieldsOf(entries[1]);
        updated.Keys.Should().Equal("smtpPassword");
        AssertWithheld(updated["smtpPassword"]);

        firstCipher.Should().NotBe(secondCipher);
        await AssertNowhereInTheLogAsync(DbContext, first, second, firstCipher, secondCipher);
    }

    /// <summary>
    /// Verifies that a secret the save left alone is not reported as changed, although every save
    /// encrypts it to a new text.
    /// </summary>
    [Fact]
    public async Task An_Untouched_Secret_Is_Not_Reported_As_Changed()
    {
        var tenant = await CreateTenantAsync();
        var client = await TenantClientAsync(tenant.Id);
        await SaveAsync(client, Email, new JsonObject { ["smtpPassword"] = $"Secret{Guid.NewGuid():N}", ["senderName"] = "One" });
        var cipher = await StoredPasswordAsync(tenant.Id);

        await SaveAsync(client, Email, new JsonObject { ["senderName"] = "One" });
        (await StoredPasswordAsync(tenant.Id)).Should().NotBe(cipher, "the save encrypted the password again");
        (await EntriesAsync(Email, tenant.Id)).Should().ContainSingle("the second save changed nothing");

        await SaveAsync(client, Email, new JsonObject { ["senderName"] = "Two" });
        FieldsOf((await EntriesAsync(Email, tenant.Id))[1]).Keys.Should().Equal("senderName");
    }

    [Fact]
    public async Task A_Setting_Is_Recorded_Property_By_Property()
    {
        var tenant = await CreateTenantAsync();
        var client = await TenantClientAsync(tenant.Id);
        await SaveAsync(client, Probe, new JsonObject { ["limit"] = 5, ["label"] = "one" });

        await SaveAsync(client, Probe, new JsonObject { ["limit"] = 6, ["enabled"] = true });
        var (response, _) = await client.DELETEAsync<SettingDeleteEndpoint, SettingDeleteRequest, EmptyResponse>(new() { Name = Probe });

        response.IsSuccessStatusCode.Should().BeTrue();
        var entries = await EntriesAsync(Probe, tenant.Id);
        entries.Select(entry => entry.Action).Should().Equal(AuditAction.Created, AuditAction.Updated, AuditAction.Deleted);
        var fields = FieldsOf(entries[1]);
        fields["limit"].Old!.GetValue<int>().Should().Be(5);
        fields["limit"].New!.GetValue<int>().Should().Be(6);
        fields["label"].Old!.GetValue<string>().Should().Be("one");
        fields["label"].New.Should().BeNull();
        fields["enabled"].New!.GetValue<bool>().Should().BeTrue();
        FieldsOf(entries[2])["limit"].Old!.GetValue<int>().Should().Be(6);
    }

    /// <summary>
    /// Verifies that a stored property the setting's class no longer has is treated as a secret, since it
    /// may have been one.
    /// </summary>
    [Fact]
    public async Task A_Property_The_Setting_No_Longer_Declares_Is_Withheld()
    {
        var tenant = await CreateTenantAsync();
        var client = await TenantClientAsync(tenant.Id);
        var retired = $"Retired{Guid.NewGuid():N}";
        await SetTenantValuesAsync(tenant.Id, Probe, new JsonObject { ["retiredKey"] = retired, ["limit"] = 5 });

        await SaveAsync(client, Probe, new JsonObject { ["limit"] = 5 });

        var fields = FieldsOf((await EntriesAsync(Probe, tenant.Id)).Should().ContainSingle().Subject);
        fields.Keys.Should().Equal("retiredKey");
        AssertWithheld(fields["retiredKey"]);
        await AssertNowhereInTheLogAsync(DbContext, retired);
    }

    private static async Task SaveAsync(HttpClient client, string name, JsonObject values)
    {
        var (response, _) = await client.PUTAsync<SettingUpdateEndpoint, SettingUpdateRequest, SettingDto>(new() { Name = name, Values = values });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private async Task<string> StoredPasswordAsync(Guid tenantId)
        => (await StoredValuesAsync(Email, tenantId))!["smtpPassword"]!.GetValue<string>();

    private async Task<List<AuditLog>> EntriesAsync(string name, Guid tenantId)
        => await DbContext.AuditLogs
            .AsNoTracking()
            .AcrossAllTenants()
            .Where(entry => entry.EntityType == nameof(SettingValue) && entry.EntityName == name && entry.TenantId == tenantId)
            .OrderBy(entry => entry.CreatedAt)
            .ThenBy(entry => entry.Id)
            .ToListAsync(TestContext.Current.CancellationToken);
}
