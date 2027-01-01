using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Entities;
using Backend.Tests.Features.Tenancy;

namespace Backend.Tests.Features.Identity.Core;

/// <summary>
/// Tests for <see cref="IUserService"/> that no endpoint can show.
/// </summary>
public class UserServiceTests(App app) : TenancyTestsBase(app)
{
    [Fact]
    public async Task Creating_An_Account_Inside_A_Tenant_Scope_Writes_No_Membership()
    {
        var tenant = await CreateTenantAsync();
        var username = $"u{Guid.NewGuid():N}";

        using (TenantContext.BeginTenant(tenant.Id))
        {
            await UserService.CreateAsync(new User { Username = username, Email = $"{username}@example.com" }, TestUsers.DefaultPassword);
        }

        var account = await DbContext.Users.SingleAsync(user => user.Username == username, TestContext.Current.CancellationToken);
        (await DbContext.TenantMemberships.AcrossAllTenants().AnyAsync(membership => membership.UserId == account.Id, TestContext.Current.CancellationToken))
            .Should().BeFalse("only the tenant membership module makes an account a member");
    }
}
