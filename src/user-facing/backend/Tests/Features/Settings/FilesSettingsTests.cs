using System.Text.Json.Nodes;
using Backend.Features.FileManagement.Core;
using Backend.Features.Settings.Endpoints.Settings;

namespace Backend.Tests.Features.Settings;

/// <summary>
/// Tests for the <c>Files</c> setting: how <c>GET /settings</c> reports its default, and that its validator
/// refuses a malformed entry and any extension on the deny list, with codes of their own.
/// </summary>
/// <remarks>
/// No test here stores a list: a stored value is the whole application's and would narrow what every
/// other test class may upload while it stands. The upload rules, a narrowed list among them, are in
/// <c>FileTypeTests</c>, which overlays the setting for its own requests.
/// </remarks>
public class FilesSettingsTests(App app) : SettingsTestsBase(app)
{
    private const string Files = FileManagementSettingsProvider.FilesSettingName;

    private static readonly string[] _defaultList =
        ["png", "jpg", "jpeg", "gif", "webp", "pdf", "txt", "csv", "docx", "xlsx", "pptx", "zip"];

    [Fact]
    public async Task No_Override_Resolves_To_The_Default_List()
    {
        var client = await SettingsClientAsync();

        var (response, list) = await client.GETAsync<SettingListEndpoint, SettingListResponse>();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var files = list.Items.Single(x => x.Name == Files);
        files.Properties.Select(x => x.Name).Should().Equal("allowedExtensions");
        var property = PropertyOf(files, "allowedExtensions");
        property.Source.Should().Be("default");
        property.IsSecret.Should().BeFalse();
        property.Value!.AsArray().Select(node => node!.GetValue<string>()).Should().Equal(_defaultList);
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
        var client = await SettingsClientAsync();

        var (response, refusal) = await client.PUTAsync<SettingUpdateEndpoint, SettingUpdateRequest, ProblemDetails>(
            new() { Name = Files, Values = AllowedExtensions("png", extension) });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        refusal.Errors.Should().Contain(x => x.Name == "values.allowedExtensions[1]" && x.Code == ErrorCodes.FileExtensionDenied.Value);
        (await StoredValuesAsync(Files)).Should().BeNull("a refused write stores nothing");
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
        var client = await SettingsClientAsync();

        var (response, refusal) = await client.PUTAsync<SettingUpdateEndpoint, SettingUpdateRequest, ProblemDetails>(
            new() { Name = Files, Values = AllowedExtensions(entry) });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        refusal.Errors.Should().Contain(x => x.Name == "values.allowedExtensions[0]" && x.Code == ErrorCodes.FileExtensionInvalid.Value);
        (await StoredValuesAsync(Files)).Should().BeNull();
    }

    [Fact]
    public async Task Null_List_Is_Refused_With_Its_Code()
    {
        var client = await SettingsClientAsync();

        var (response, refusal) = await client.PUTAsync<SettingUpdateEndpoint, SettingUpdateRequest, ProblemDetails>(
            new() { Name = Files, Values = new JsonObject { ["allowedExtensions"] = null } });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        refusal.Errors.Should().Contain(x => x.Name == "values.allowedExtensions" && x.Code == ErrorCodes.FileExtensionInvalid.Value);
    }

    private static JsonObject AllowedExtensions(params string[] extensions)
        => new() { ["allowedExtensions"] = new JsonArray([.. extensions.Select(extension => (JsonNode)JsonValue.Create(extension))]) };
}
