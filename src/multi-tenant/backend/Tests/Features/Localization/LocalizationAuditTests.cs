using Backend.Features.Audit.Core;
using Backend.Features.Localization.Core.Entities;
using Backend.Features.Localization.Endpoints.Localization;
using static Backend.Tests.Features.Audit.AuditEntries;

namespace Backend.Tests.Features.Localization;

/// <summary>
/// Tests that translation overrides and language settings are recorded in the audit log.
/// </summary>
public class LocalizationAuditTests(App app) : LocalizationTestsBase(app)
{
    /// <summary>Verifies that an update, which records only the value, still says which language it was in.</summary>
    [Fact]
    public async Task A_Text_Is_Recorded_Under_Its_Key_And_Language()
    {
        var tenant = await CreateTenantAsync();
        var member = await CreateTenantUserAsync(tenant.Id, await CreateTenantRoleAsync(tenant.Id, Allow.Localization_Update));
        var client = await ClientForAsync(member.Username, tenant.Id);
        var key = AnyShippedKey();

        await client.PUTAsync<TextUpdateEndpoint, TextUpdateRequest, EmptyResponse>(new() { Culture = Culture, Key = key, Value = "first" });
        var id = await DbContext.LocalizationTexts.AsNoTracking().AcrossAllTenants()
            .Where(row => row.TenantId == tenant.Id && row.Key == key)
            .Select(row => row.Id)
            .SingleAsync(TestContext.Current.CancellationToken);
        await client.PUTAsync<TextUpdateEndpoint, TextUpdateRequest, EmptyResponse>(new() { Culture = Culture, Key = key, Value = "second" });
        await client.DELETEAsync<TextDeleteEndpoint, TextDeleteRequest, EmptyResponse>(new() { Culture = Culture, Key = key });

        var entries = await EntriesOfAsync<LocalizationText>(DbContext, id);
        entries.Select(entry => entry.Action).Should().Equal(AuditAction.Created, AuditAction.Updated, AuditAction.Deleted);
        entries.Should().OnlyContain(entry => entry.EntityName == $"{key} | {Culture}" && entry.ActorId == member.Id && entry.TenantId == tenant.Id);
        var updated = FieldsOf(entries[1]);
        updated.Keys.Should().Equal("value");
        updated["value"].Old!.GetValue<string>().Should().Be("first");
        updated["value"].New!.GetValue<string>().Should().Be("second");
    }

    [Fact]
    public async Task The_Languages_Are_Recorded_As_Lists()
    {
        var second = RequireSecondCulture();
        var tenant = await CreateTenantAsync();
        var member = await CreateTenantUserAsync(tenant.Id, await CreateTenantRoleAsync(tenant.Id, Allow.Localization_Update));
        var client = await ClientForAsync(member.Username, tenant.Id);

        await client.PUTAsync<LanguagesUpdateEndpoint, LanguagesUpdateRequest, EmptyResponse>(new() { EnabledCultures = [Culture] });
        var id = await DbContext.LanguageSettings.AsNoTracking().AcrossAllTenants()
            .Where(row => row.TenantId == tenant.Id)
            .Select(row => row.Id)
            .SingleAsync(TestContext.Current.CancellationToken);
        await client.PUTAsync<LanguagesUpdateEndpoint, LanguagesUpdateRequest, EmptyResponse>(
            new() { EnabledCultures = [Culture, second], DefaultCulture = second });
        await client.PUTAsync<LanguagesUpdateEndpoint, LanguagesUpdateRequest, EmptyResponse>(
            new() { EnabledCultures = [Culture, second], DefaultCulture = second });

        var entries = await EntriesOfAsync<LanguageSetting>(DbContext, id);
        entries.Select(entry => entry.Action).Should().Equal([AuditAction.Created, AuditAction.Updated], "the last save changed nothing");
        entries.Should().OnlyContain(entry => entry.ActorId == member.Id && entry.TenantId == tenant.Id);
        var updated = FieldsOf(entries[1]);
        updated.Keys.Should().BeEquivalentTo("enabledCultures", "defaultCulture");
        updated["enabledCultures"].Old!.AsArray().Select(node => node!.GetValue<string>()).Should().Equal(Culture);
        updated["enabledCultures"].New!.AsArray().Select(node => node!.GetValue<string>()).Should().Equal(Culture, second);
        updated["defaultCulture"].Old.Should().BeNull();
        updated["defaultCulture"].New!.GetValue<string>().Should().Be(second);
    }
}
