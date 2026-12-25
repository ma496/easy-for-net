using System.Net;
using Backend.Features.Tenancy.Core;

namespace Backend.Tests.Base;

/// <summary>
/// Tests that a list answers 400 for a NUL in the texts it filters by. PostgreSQL refuses one, which without
/// the rule reaches the caller as a 500.
/// </summary>
public class ListTextTests(App app) : AppTestsBase(app)
{
    [Theory]
    [InlineData(TestUsers.TenantAdminUsername, "users?search")]
    [InlineData(TestUsers.TenantAdminUsername, "roles?search")]
    [InlineData(TestUsers.TenantAdminUsername, "notifications?search")]
    [InlineData(TestUsers.TenantAdminUsername, "notifications?group")]
    [InlineData(TestUsers.TenantAdminUsername, "audit-logs?search")]
    [InlineData(TestUsers.TenantAdminUsername, "localization/texts?culture=en&filter")]
    [InlineData(TestUsers.PlatformAdminUsername, "tenants?search")]
    [InlineData(TestUsers.PlatformAdminUsername, "tenants/{tenant}/members?search")]
    [InlineData(TestUsers.PlatformAdminUsername, "editions?search")]
    public async Task A_List_Refuses_A_Nul(string username, string query)
    {
        await SetAuthTokenAsync(username);
        var tenantId = await DbContext.Tenants
            .Where(tenant => tenant.IdentifierNormalized == TenancyConstants.BootstrapTenantIdentifier)
            .Select(tenant => tenant.Id)
            .SingleAsync(TestContext.Current.CancellationToken);
        query = query.Replace("{tenant}", tenantId.ToString(), StringComparison.Ordinal);

        var ordinary = await Client.GetAsync($"api/{query}=ab", TestContext.Current.CancellationToken);
        var refused = await Client.GetAsync($"api/{query}=a%00b", TestContext.Current.CancellationToken);

        ordinary.StatusCode.Should().Be(HttpStatusCode.OK);
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
