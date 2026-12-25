using System.Net;

namespace Backend.Tests.Base;

/// <summary>
/// Tests that a list answers 400 for a NUL in the texts it filters by. PostgreSQL refuses one, which without
/// the rule reaches the caller as a 500.
/// </summary>
public class ListTextTests(App app) : AppTestsBase(app)
{
    [Theory]
    [InlineData("users?search")]
    [InlineData("roles?search")]
    [InlineData("notifications?search")]
    [InlineData("notifications?group")]
    [InlineData("audit-logs?search")]
    [InlineData("localization/texts?culture=en&filter")]
    [InlineData("seo/pages?search")]
    public async Task A_List_Refuses_A_Nul(string query)
    {
        await SetAuthTokenAsync();

        var ordinary = await Client.GetAsync($"api/{query}=ab", TestContext.Current.CancellationToken);
        var refused = await Client.GetAsync($"api/{query}=a%00b", TestContext.Current.CancellationToken);

        ordinary.StatusCode.Should().Be(HttpStatusCode.OK);
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
