using System.Text.Json.Nodes;
using Backend.Features.Audit.Core;
using Backend.Features.Settings.Core;
using Backend.Features.Settings.Core.Entities;
using Backend.Features.Settings.Endpoints.Settings;
using Backend.Tests.Features.Settings;
using static Backend.Tests.Features.Audit.AuditEntries;

namespace Backend.Tests.Features.Audit;

/// <summary>
/// Tests for the <c>AuditLog</c> setting: its default, its limits, that the platform alone may set it, and that
/// changing it is recorded in the log it shortens.
/// </summary>
public class AuditLogSettingsTests(App app) : SettingsTestsBase(app)
{
    private const string AuditLog = AuditLogSettingsProvider.AuditLogSettingName;
    private const string RetentionDays = "retentionDays";

    [Fact]
    public async Task Entries_Are_Kept_180_Days_By_Default()
    {
        var client = await PlatformClientAsync();

        var (response, list) = await client.GETAsync<SettingListEndpoint, SettingListResponse>();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        list.Items.Single(x => x.Name == AuditLog).Properties.Should().ContainSingle();
        var property = PropertyOf(list, AuditLog, RetentionDays);
        property.Value!.GetValue<int>().Should().Be(180);
        property.Source.Should().Be("default");
        property.IsPlatformOnly.Should().BeTrue();
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(29)]
    [InlineData(3_651)]
    public async Task A_Period_Outside_The_Limits_Is_Refused(int days)
    {
        var client = await PlatformClientAsync();

        var (response, refusal) = await client.PUTAsync<SettingUpdateEndpoint, SettingUpdateRequest, ProblemDetails>(Period(days));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        refusal.Errors.Should().Contain(x => x.Code == ErrorCodes.AuditLogRetentionInvalid.Value && x.Name == $"values.{RetentionDays}");
        (await StoredValuesAsync(AuditLog, null)).Should().BeNull("a refused write stores nothing");
    }

    [Theory]
    [InlineData(30)]
    [InlineData(3_650)]
    public async Task The_Limits_Themselves_Are_Accepted(int days)
    {
        var client = await PlatformClientAsync();

        var (response, updated) = await client.PUTAsync<SettingUpdateEndpoint, SettingUpdateRequest, SettingDto>(Period(days));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        PropertyOf(updated, RetentionDays).Value!.GetValue<int>().Should().Be(days);
        PropertyOf(updated, RetentionDays).Source.Should().Be("platform");
    }

    [Fact]
    public async Task A_Tenant_May_Not_Set_Its_Own_Period()
    {
        var tenant = await CreateTenantAsync();
        var client = await TenantClientAsync(tenant.Id);

        var (response, refusal) = await client.PUTAsync<SettingUpdateEndpoint, SettingUpdateRequest, ProblemDetails>(Period(30));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        refusal.Errors.Should().ContainSingle()
            .Which.Code.Should().Be(ErrorCodes.SettingPropertyPlatformOnly.Value);
        (await StoredValuesAsync(AuditLog, tenant.Id)).Should().BeNull("a refused write stores nothing");
    }

    /// <summary>Verifies that whoever shortens the log leaves the change, and the period before it, in the log.</summary>
    [Fact]
    public async Task Changing_The_Period_Is_Recorded()
    {
        var startedAt = DateTime.UtcNow;
        var client = await PlatformClientAsync();

        await client.PUTAsync<SettingUpdateEndpoint, SettingUpdateRequest, SettingDto>(Period(90));
        await client.PUTAsync<SettingUpdateEndpoint, SettingUpdateRequest, SettingDto>(Period(30));

        // One row serves the whole application, so earlier tests' entries are told apart by time.
        var entries = await DbContext.AuditLogs
            .AsNoTracking()
            .AcrossAllTenants()
            .Where(entry => entry.EntityType == nameof(SettingValue) && entry.EntityName == AuditLog && entry.CreatedAt >= startedAt)
            .OrderBy(entry => entry.CreatedAt)
            .ThenBy(entry => entry.Id)
            .ToListAsync(TestContext.Current.CancellationToken);

        entries.Select(entry => entry.Action).Should().Equal(AuditAction.Created, AuditAction.Updated);
        entries.Should().OnlyContain(entry => entry.TenantId == null && entry.ActorId == TestUsers.PlatformAdminUserId);
        var change = FieldsOf(entries[1])[RetentionDays];
        change.Old!.GetValue<int>().Should().Be(90);
        change.New!.GetValue<int>().Should().Be(30);
    }

    private static SettingUpdateRequest Period(int days) => new() { Name = AuditLog, Values = new JsonObject { [RetentionDays] = days } };
}
