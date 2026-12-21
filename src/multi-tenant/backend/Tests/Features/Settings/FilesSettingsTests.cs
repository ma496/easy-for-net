using System.Text.Json.Nodes;
using Backend.Features.FileManagement.Core;
using Backend.Features.Settings.Core;
using Backend.Features.Settings.Endpoints.Settings;

namespace Backend.Tests.Features.Settings;

/// <summary>
/// Tests for the <c>Files</c> setting: how <c>GET /settings</c> reports its default, that a tenant may
/// narrow and widen the list, and that its validator refuses a malformed entry and any extension on the
/// deny list, with codes of their own.
/// </summary>
/// <remarks>
/// Every write is a tenant's, for a tenant the test creates: a platform list would narrow what every
/// other test class may upload while it stands. Nothing here uploads - the upload rules are in
/// <c>FileTypeTests</c>, in the file suite's collection.
/// </remarks>
public class FilesSettingsTests(App app) : SettingsTestsBase(app)
{
    private const string Files = FileManagementSettingsProvider.FilesSettingName;

    private static readonly string[] _defaultList =
        ["png", "jpg", "jpeg", "gif", "webp", "pdf", "txt", "csv", "docx", "xlsx", "pptx", "zip"];

    [Fact]
    public async Task No_Overrides_Resolve_To_The_Default_List()
    {
        var tenant = await CreateTenantAsync();
        var client = await TenantClientAsync(tenant.Id);

        var (response, list) = await client.GETAsync<SettingListEndpoint, SettingListResponse>();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var files = list.Items.Single(x => x.Name == Files);
        files.Properties.Select(x => x.Name).Should().Equal("allowedExtensions");
        var property = PropertyOf(files, "allowedExtensions");
        property.Source.Should().Be("default");
        property.IsSecret.Should().BeFalse();
        property.IsPlatformOnly.Should().BeFalse();
        ExtensionsOf(property.Value).Should().Equal(_defaultList);

        var resolved = await Service<ISettingProvider>().GetAsync<FileManagementSettings>(tenant.Id, TestContext.Current.CancellationToken);
        resolved.AllowedExtensions.Should().Equal(_defaultList);
    }

    [Fact]
    public async Task Tenant_May_Narrow_And_Widen_Its_List()
    {
        var tenant = await CreateTenantAsync();
        var client = await TenantClientAsync(tenant.Id);

        var (response, updated) = await client.PUTAsync<SettingUpdateEndpoint, SettingUpdateRequest, SettingDto>(
            new() { Name = Files, Values = AllowedExtensions("pdf", "md", "json") });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var property = PropertyOf(updated, "allowedExtensions");
        property.Source.Should().Be("tenant");
        ExtensionsOf(property.Value).Should().Equal("pdf", "md", "json");
        ExtensionsOf((await StoredValuesAsync(Files, tenant.Id))!["allowedExtensions"]).Should().Equal("pdf", "md", "json");

        var other = await CreateTenantAsync();
        (await Service<ISettingProvider>().GetAsync<FileManagementSettings>(other.Id, TestContext.Current.CancellationToken))
            .AllowedExtensions.Should().Equal(_defaultList, "another tenant keeps the default");
    }

    [Fact]
    public async Task Tenant_May_Save_An_Empty_List_Of_Its_Own()
    {
        var tenant = await CreateTenantAsync();
        var client = await TenantClientAsync(tenant.Id);

        var (response, updated) = await client.PUTAsync<SettingUpdateEndpoint, SettingUpdateRequest, SettingDto>(
            new() { Name = Files, Values = AllowedExtensions() });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var property = PropertyOf(updated, "allowedExtensions");
        property.Source.Should().Be("tenant", "an empty list is the tenant's own value, not a reset to the inherited one");
        ExtensionsOf(property.Value).Should().BeEmpty();
        (await Service<ISettingProvider>().GetAsync<FileManagementSettings>(tenant.Id, TestContext.Current.CancellationToken))
            .AllowedExtensions.Should().BeEmpty("an empty list allows no upload at all");
    }

    [Theory]
    [InlineData("html")]
    [InlineData("svg")]
    [InlineData("js")]
    [InlineData("exe")]
    [InlineData("aspx")]
    [InlineData("hta")]
    public async Task Denied_Extension_Is_Refused_With_Its_Code(string extension)
    {
        var tenant = await CreateTenantAsync();
        var client = await TenantClientAsync(tenant.Id);

        var (response, refusal) = await client.PUTAsync<SettingUpdateEndpoint, SettingUpdateRequest, ProblemDetails>(
            new() { Name = Files, Values = AllowedExtensions("png", extension) });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        refusal.Errors.Select(x => x.Code).Should().Contain(ErrorCodes.FileExtensionDenied.Value);
        refusal.Errors.Should().Contain(x => x.Name == "values.allowedExtensions[1]" && x.Code == ErrorCodes.FileExtensionDenied.Value);
        (await StoredValuesAsync(Files, tenant.Id)).Should().BeNull("a refused write stores nothing");
    }

    [Fact]
    public async Task Denied_Extension_Is_Refused_For_The_Platform_Too()
    {
        var platform = await PlatformClientAsync();

        var (response, refusal) = await platform.PUTAsync<SettingUpdateEndpoint, SettingUpdateRequest, ProblemDetails>(
            new() { Name = Files, Values = AllowedExtensions("svg") });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        refusal.Errors.Select(x => x.Code).Should().Contain(ErrorCodes.FileExtensionDenied.Value);
        (await StoredValuesAsync(Files, null)).Should().BeNull();
    }

    [Theory]
    [InlineData("PNG")]
    [InlineData(".png")]
    [InlineData("")]
    [InlineData("tar.gz")]
    [InlineData("a-b")]
    [InlineData("abcdefghijklmnopq")]
    public async Task Malformed_Entry_Is_Refused_With_Its_Code(string entry)
    {
        var tenant = await CreateTenantAsync();
        var client = await TenantClientAsync(tenant.Id);

        var (response, refusal) = await client.PUTAsync<SettingUpdateEndpoint, SettingUpdateRequest, ProblemDetails>(
            new() { Name = Files, Values = AllowedExtensions(entry) });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        refusal.Errors.Should().Contain(x => x.Name == "values.allowedExtensions[0]" && x.Code == ErrorCodes.FileExtensionInvalid.Value);
        (await StoredValuesAsync(Files, tenant.Id)).Should().BeNull();
    }

    [Fact]
    public async Task Null_List_Is_Refused_With_Its_Code()
    {
        var tenant = await CreateTenantAsync();
        var client = await TenantClientAsync(tenant.Id);

        var (response, refusal) = await client.PUTAsync<SettingUpdateEndpoint, SettingUpdateRequest, ProblemDetails>(
            new() { Name = Files, Values = new JsonObject { ["allowedExtensions"] = null } });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        refusal.Errors.Should().Contain(x => x.Name == "values.allowedExtensions" && x.Code == ErrorCodes.FileExtensionInvalid.Value);
    }

    [Fact]
    public async Task Sixteen_Character_Extension_Is_Accepted()
    {
        var tenant = await CreateTenantAsync();
        var client = await TenantClientAsync(tenant.Id);

        var (response, _) = await client.PUTAsync<SettingUpdateEndpoint, SettingUpdateRequest, SettingDto>(
            new() { Name = Files, Values = AllowedExtensions("abcdefghijklmnop", "7z", "mp4") });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static JsonObject AllowedExtensions(params string[] extensions)
        => new() { ["allowedExtensions"] = new JsonArray([.. extensions.Select(extension => (JsonNode)JsonValue.Create(extension))]) };

    private static List<string> ExtensionsOf(JsonNode? value)
        => [.. value!.AsArray().Select(node => node!.GetValue<string>())];
}
